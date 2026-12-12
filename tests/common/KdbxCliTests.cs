using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using KeePassXC.Kdbx;
using KeePassXCCardPrint.Archive;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.Testing;

// Independent implementation: never run the CLI against a user's vault.
internal static class KdbxCliTests
{
    private const string SourcePassword = "SYNTHETIC_cli_source";
    private const string TargetPassword = "SYNTHETIC_cli_restored";
    private const string EntrySecret = "SYNTHETIC_cli_entry";
    private static readonly byte[] Attachment = [0, 1, 255, 3, 0, 9];

    internal static string Run(string folder, CancellationToken token)
    {
        var tools = Path.Combine(AppContext.BaseDirectory, "compat-cli");
        if (!Directory.Exists(tools)) throw new InvalidDataException("Pinned KeePassXC CLI missing. Build the test host again.");
        var executables = Directory.GetFiles(tools, "keepassxc-cli.exe", SearchOption.AllDirectories);
        Require(executables.Length == 1, "one pinned CLI executable");
        var work = Path.Combine(folder, "cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var cli = new Client(executables[0], work, token);
        var report = new List<string>();
        Exception? testFailure = null;
        void Case(string name, Action action)
        {
            token.ThrowIfCancellationRequested();
            try { action(); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Never propagate command output, decrypted XML or paths to the report.
                throw new InvalidDataException("KDBX CLI/" + name + ": " + (ex is CliCheckException ? ex.Message : ex.GetType().Name));
            }
            report.Add("[PASS] kdbx-cli/" + name);
        }
        try
        {
            Case("pinned executable version", () => Require(cli.Ok([], "--version").Trim().Split('\n').Any(s => s.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() == "2.8.0"), "KeePassXC 2.8.0 version"));
            Case("read-only key fixture cleanup", () => ReadOnlyCleanup(work));
            Case("CLI source to Card Print to CLI", () => Inbound(cli, work, token));
            foreach (var version in new[] { new KdbxVersion(3, 1), new KdbxVersion(4, 0), new KdbxVersion(4, 1) })
                Case("external read and recovery " + version, () => Outbound(cli, work, version, token));
            Case("ChaCha20 and Argon2d with passkey", () => Algorithms(cli, work, CipherAlgorithm.ChaCha20, Argon2Type.D, token));
            Case("Twofish and Argon2id with passkey", () => Algorithms(cli, work, CipherAlgorithm.Twofish256Cbc, Argon2Type.Id, token));
            Case("CLI key-file and password", () => Combined(cli, work, token));
            Case("external credential and corruption rejection", () => Negative(cli, work));
        }
        catch (Exception ex)
        {
            testFailure = ex;
            throw;
        }
        finally
        {
            try { DeleteFixtureDirectory(work); }
            catch (Exception ex)
            {
                // Keep the original (already sanitized by Case) failure visible.
                // Cleanup must fail the suite too, but never replace the reason
                // an interoperability assertion failed with a raw path or output.
                string message = "KDBX CLI fixture cleanup failed: " + ex.GetType().Name;
                if (testFailure is not null)
                    message += "; previous failure: " + (testFailure is InvalidDataException
                        ? testFailure.Message : testFailure.GetType().Name);
                throw new InvalidDataException(message, testFailure ?? ex);
            }
        }
        return string.Join("\n", report);
    }

    // KeePassXC FileKey::create sets QFile::ReadUser after writing the key.
    // Windows refuses Directory.Delete(recursive: true) for read-only files.
    // Clear only that attribute, only on our known generated key, after the
    // interoperability checks. Never change permissions on any input vault.
    private static void DeleteFixtureDirectory(string work)
    {
        if ((File.GetAttributes(work) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Unexpected fixture directory reparse point.");
        string key = Path.Combine(work, "combined.keyx");
        if (File.Exists(key))
        {
            var attributes = File.GetAttributes(key);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Unexpected fixture key reparse point.");
            if ((attributes & FileAttributes.ReadOnly) != 0)
            {
                var writable = attributes & ~FileAttributes.ReadOnly;
                File.SetAttributes(key, writable == 0 ? FileAttributes.Normal : writable);
            }
        }
        Directory.Delete(work, recursive: true);
    }

    private static void ReadOnlyCleanup(string work)
    {
        string probe = Path.Combine(work, "cleanup-probe");
        Directory.CreateDirectory(probe);
        string key = Path.Combine(probe, "combined.keyx");
        try
        {
            File.WriteAllBytes(key, [1, 2, 3]);
            File.SetAttributes(key, File.GetAttributes(key) | FileAttributes.ReadOnly);
            Require((File.GetAttributes(key) & FileAttributes.ReadOnly) != 0,
                "synthetic fixture key is read-only");
        }
        finally { DeleteFixtureDirectory(probe); }
        Require(!Directory.Exists(probe), "read-only fixture directory removed");
    }

    private static void Require(bool ok, string label)
    {
        if (!ok) throw new CliCheckException(label);
    }
    private sealed class CliCheckException(string label) : Exception(label) { }
    private static byte[] Hash(string path) { using var stream = File.OpenRead(path); return SHA256.HashData(stream); }

    private static void Inbound(Client cli, string work, CancellationToken token)
    {
        string source = Path.Combine(work, "cli-source.kdbx"), target = Path.Combine(work, "cli-restored.kdbx");
        cli.Ok([SourcePassword, SourcePassword], "db-create", "-q", "--set-password", "--decryption-time", "100", source);
        cli.Ok([SourcePassword], "mkdir", "-q", source, "Nested");
        cli.Ok([SourcePassword, EntrySecret], "add", "-q", "-p", "--username", "cli-user", "--url", "https://example.invalid", "--notes", "first", source, "Nested/Fixture");
        string attachmentPath = Path.Combine(work, "synthetic.bin");
        File.WriteAllBytes(attachmentPath, Attachment);
        cli.Ok([SourcePassword], "attachment-import", "-q", source, "Nested/Fixture", "fixture.bin", attachmentPath);
        cli.Ok([SourcePassword], "edit", "-q", "--notes", "second", source, "Nested/Fixture");
        byte[] before = Hash(source);
        var xml = cli.Export(source, SourcePassword);
        var snapshot = new KdbxVaultReader().ReadAsync(new(source, SourcePassword, null, false, 2, false, null)).GetAwaiter().GetResult();
        try
        {
            var archive = snapshot.Archive ?? throw new CliCheckException("source archive available");
            var printed = snapshot.Records.Single();
            Require(printed.Title == "Fixture" && printed.Group == "Nested" && printed.UserName == "cli-user" && printed.Password == EntrySecret && printed.Notes == "second" && printed.HasAttachments, "CLI-created printable record");
            var group = archive.Root.Children.OfType<ArchiveGroup>().Single(g => g.Name == "Nested");
            var record = group.Children.OfType<ArchiveRecord>().Single();
            Require(record.Attachments.Single().Data.Span.SequenceEqual(Attachment) && record.History.Any(h => h.Fields.Any(f => f.Name == "Notes" && f.Value == "first")), "CLI-created attachment and historical entry");
            CompareArchive(archive, xml, cli, source, SourcePassword);
            KdbxArchiveWriter.Write(archive, target, TargetPassword, token);
            CompareArchive(archive, cli.Export(target, TargetPassword), cli, target, TargetPassword);
            // Exercise the production archive codec, independent of the old direct writer path.
            using var identity = KpcSourceIdentity.New(archive);
            using var encryption = KpcEncryptionContext.New(SourcePassword, token);
            using var revision = KpcArchiveCore.Create(archive, identity, record.Uuid,
                new KpcSelection(KpcSelectionMode.Full, KpcSelectionFlags.Attachments | KpcSelectionFlags.History | KpcSelectionFlags.CustomIcons), encryption, token);
            using var decryption = KpcEncryptionContext.ForEnvelope(revision.Bytes, SourcePassword, token);
            using var document = KpcArchiveCore.Open(revision.Bytes, revision.RecordId, revision.RevisionId, decryption, token);
            var paperTarget = Path.Combine(work, "cli-kpc-recovered.kdbx");
            KpcRecoveryProjection.WriteSingle(document, paperTarget, TargetPassword, token);
            var external = CompareDocumentRoot(cli.Export(paperTarget, TargetPassword));
            var externalRoot = external.Element("Root")?.Element("Group") ?? throw new CliCheckException("KPC recovered root");
            Require(externalRoot.Element("UUID")?.Value == Id(archive.RootUuid), "KPC recovered root UUID");
            var externalGroup = Find(externalRoot.Elements("Group"), group.Uuid);
            var externalEntry = Find(externalGroup.Elements("Entry"), record.Uuid);
            Require(externalGroup.Element("Name")?.Value == group.Name, "KPC recovered group name");
            var externalFields = externalEntry.Elements("String").ToDictionary(x => x.Element("Key")?.Value ?? "", StringComparer.Ordinal);
            foreach (var field in record.Fields)
            {
                Require(externalFields.TryGetValue(field.Name, out var fieldNode), "KPC external exact field name");
                var value = fieldNode!.Element("Value");
                Require(value?.Value == field.Value, "KPC external exact value");
                if (field.IsProtected) Require(string.Equals((string?)value?.Attribute("ProtectInMemory"), "True", StringComparison.OrdinalIgnoreCase), "KPC external protection");
            }
            Require(externalEntry.Element("History")?.Elements("Entry").Count() == record.History.Count, "KPC external history count");
            cli.CheckAttachment(paperTarget, TargetPassword, "Nested/Fixture", record.Attachments.Single());
            Require(before.AsSpan().SequenceEqual(Hash(source)), "CLI source unchanged by import and recovery");
        }
        finally
        {
            snapshot.ReleaseArchive();
            foreach (var item in snapshot.Records)
            {
                if (item.IconImageOwned) item.IconImage?.Dispose();
                if (item.GroupIconImageOwned) item.GroupIconImage?.Dispose();
                if (item.CustomIconPng is { } bytes) CryptographicOperations.ZeroMemory(bytes);
                item.AdditionalFields.Clear();
            }
        }
    }

    private static void Outbound(Client cli, string work, KdbxVersion version, CancellationToken token)
    {
        string source = ArchiveSourceTests.WriteFixture(work, version, token);
        var before = Hash(source);
        using var input = KdbxDatabase.OpenWithPassword(source, ArchiveSourceTests.FixturePassword, ct: token);
        using var archive = KdbxArchiveCapture.Capture(input);
        CompareArchive(archive, cli.Export(source, ArchiveSourceTests.FixturePassword), cli, source, ArchiveSourceTests.FixturePassword);
        string target = Path.Combine(work, "external-recovered-" + version + ".kdbx");
        KdbxArchiveWriter.Write(archive, target, TargetPassword, token);
        CompareArchive(archive, cli.Export(target, TargetPassword), cli, target, TargetPassword);
        Require(before.AsSpan().SequenceEqual(Hash(source)), "library source unchanged");
    }

    private static void Algorithms(Client cli, string work, CipherAlgorithm cipher, Argon2Type type, CancellationToken token)
    {
        string original = Path.Combine(work, "cipher-" + cipher + ".kdbx");
        string target = Path.Combine(work, "restored-" + cipher + ".kdbx");
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var db = KdbxDatabase.Create(SourcePassword, new KdbxSettings
        {
            SaveVersionMode = KdbxSaveVersionMode.Explicit, TargetVersion = new KdbxVersion(4, 1),
            Cipher = cipher, Kdf = new Argon2Kdf(RandomNumberGenerator.GetBytes(32), 2, 8192, 2, type)
        });
        var entry = new Entry { Title = "Passkey fixture", Password = EntrySecret };
        entry.Strings["KPEX_PASSKEY_CREDENTIAL_ID"] = new EntryString { Value = "AQIDBA", Protected = true };
        entry.Strings["KPEX_PASSKEY_USER_HANDLE"] = new EntryString { Value = "BQYHCA", Protected = true };
        entry.Strings["KPEX_PASSKEY_RELYING_PARTY"] = new EntryString { Value = "example.invalid" };
        entry.Strings["KPEX_PASSKEY_USERNAME"] = new EntryString { Value = "synthetic" };
        entry.Strings["KPEX_PASSKEY_PRIVATE_KEY_PEM"] = new EntryString { Value = signingKey.ExportPkcs8PrivateKeyPem(), Protected = true };
        db.RootGroup.AddEntry(entry);
        db.SaveAs(original, token);
        var before = Hash(original);
        using var archive = KdbxArchiveCapture.Capture(db);
        CompareArchive(archive, cli.Export(original, SourcePassword), cli, original, SourcePassword);
        KdbxArchiveWriter.Write(archive, target, TargetPassword, token);
        CompareArchive(archive, cli.Export(target, TargetPassword), cli, target, TargetPassword);
        Require(before.AsSpan().SequenceEqual(Hash(original)), "algorithm fixture unchanged");
    }

    private static void Combined(Client cli, string work, CancellationToken token)
    {
        string path = Path.Combine(work, "combined.kdbx"), key = Path.Combine(work, "combined.keyx");
        cli.Ok([SourcePassword, SourcePassword], "db-create", "-q", "--set-password", "--set-key-file", key, "--decryption-time", "100", path);
        cli.Ok([SourcePassword, EntrySecret], "add", "-q", "-p", "--key-file", key, path, "Combined fixture");
        var before = Hash(path); var keyHash = Hash(key);
        using var composite = new CompositeKey(SourcePassword, key);
        using var db = KdbxDatabase.OpenWithKey(path, composite, token);
        Require(db.FindEntry("Combined fixture")?.Password == EntrySecret, "independent password and key-file unlock");
        using var archive = KdbxArchiveCapture.Capture(db);
        string target = Path.Combine(work, "combined-restored.kdbx");
        KdbxArchiveWriter.Write(archive, target, TargetPassword, token);
        CompareArchive(archive, cli.Export(target, TargetPassword), cli, target, TargetPassword);
        Require(before.AsSpan().SequenceEqual(Hash(path)) && keyHash.AsSpan().SequenceEqual(Hash(key)), "combined source and key file unchanged");
    }

    private static void Negative(Client cli, string work)
    {
        string target = Path.Combine(work, "cli-restored.kdbx");
        var before = Hash(target);
        Require(cli.Run([SourcePassword], "export", "-q", "--format", "xml", target).ExitCode != 0, "CLI rejects original master credential");
        string damaged = Path.Combine(work, "damaged.kdbx");
        File.Copy(target, damaged);
        using (var stream = new FileStream(damaged, FileMode.Open, FileAccess.Write, FileShare.None)) stream.SetLength(12);
        Require(cli.Run([TargetPassword], "export", "-q", "--format", "xml", damaged).ExitCode != 0, "CLI rejects truncated KDBX");
        CompareDocumentRoot(cli.Export(target, TargetPassword));
        Require(before.AsSpan().SequenceEqual(Hash(target)), "external negative checks do not modify valid target");
    }

    private static XElement CompareDocumentRoot(XDocument doc) => doc.Root is { Name.LocalName: "KeePassFile" } root ? root : throw new CliCheckException("valid independent XML document");
    private static void CompareArchive(ArchiveDatabase archive, XDocument document, Client cli, string path, string credential)
    {
        var root = CompareDocumentRoot(document);
        Require(root.Element("Meta") is not null, "XML metadata");
        var group = root.Element("Root")?.Element("Group") ?? throw new CliCheckException("XML root group");
        // KeePassXC may add absent standard empty fields and reorder siblings.
        // Compare identifiers, hierarchy, exact represented values, protected fields,
        // history and live binary bytes; do not require XML byte or layout identity.
        CompareGroup(archive.Root, group, "");
        void CompareGroup(ArchiveGroup expected, XElement actual, string groupPath)
        {
            Require(actual.Element("UUID")?.Value == Id(expected.Uuid) && actual.Element("Name")?.Value == expected.Name, "external group identity and name");
            var groups = actual.Elements("Group").ToArray(); var entries = actual.Elements("Entry").ToArray();
            Require(groups.Length == expected.Children.OfType<ArchiveGroup>().Count() && entries.Length == expected.Children.OfType<ArchiveRecord>().Count(), "external group membership");
            foreach (var g in expected.Children.OfType<ArchiveGroup>()) CompareGroup(g, Find(groups, g.Uuid), Join(groupPath, g.Name));
            foreach (var e in expected.Children.OfType<ArchiveRecord>()) CompareEntry(e, Find(entries, e.Uuid), Join(groupPath, e.Fields.Single(f => f.Name == "Title").Value));
        }
        void CompareEntry(ArchiveRecord expected, XElement actual, string? entryPath)
        {
            Require(actual.Element("UUID")?.Value == Id(expected.Uuid), "external entry identity");
            var fields = actual.Elements("String").ToDictionary(x => x.Element("Key")?.Value ?? "", StringComparer.Ordinal);
            foreach (var field in expected.Fields)
            {
                Require(fields.TryGetValue(field.Name, out var node), "external field presence and exact name");
                var value = node!.Element("Value") ?? throw new CliCheckException("external field value present");
                Require(value.Value == field.Value, "external exact field value");
                if (field.IsProtected) Require(string.Equals((string?)value.Attribute("ProtectInMemory"), "True", StringComparison.OrdinalIgnoreCase), "external protected field");
            }
            foreach (var pair in fields)
                if (!expected.Fields.Any(f => f.Name == pair.Key))
                    Require((pair.Key is "Title" or "UserName" or "Password" or "URL" or "Notes") && string.IsNullOrEmpty(pair.Value.Element("Value")?.Value), "only absent standard empty fields may be materialized");
            var binaries = actual.Elements("Binary").ToDictionary(x => x.Element("Key")?.Value ?? "", StringComparer.Ordinal);
            Require(binaries.Count == expected.Attachments.Count, "external attachment count");
            foreach (var binary in expected.Attachments)
            {
                Require(binaries.TryGetValue(binary.Name, out var node), "external attachment name");
                // KDBX 4 XML export has no embedded binary pool. Read live attachments
                // independently using the binary-aware CLI command. The CLI has no
                // history-attachment export command; compare historical names here.
                if (entryPath is not null)
                    cli.CheckAttachment(path, credential, entryPath, binary);
            }
            var history = actual.Element("History")?.Elements("Entry").ToArray() ?? [];
            Require(history.Length == expected.History.Count, "external history count");
            for (int i = 0; i < history.Length; i++) CompareEntry(expected.History[i], history[i], null);
        }
    }
    private static string Join(string prefix, string name) => prefix.Length == 0 ? name : prefix + "/" + name;
    private static string Id(Guid id) => Convert.ToBase64String(id.ToByteArray());
    private static XElement Find(IEnumerable<XElement> nodes, Guid id) => nodes.SingleOrDefault(x => x.Element("UUID")?.Value == Id(id)) ?? throw new CliCheckException("external UUID lookup");

    private sealed class Client(string executable, string work, CancellationToken token)
    {
        internal (int ExitCode, string Output) Run(string[] input, params string[] args)
        {
            token.ThrowIfCancellationRequested();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            var start = new ProcessStartInfo(executable)
            {
                WorkingDirectory = work, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            start.Environment["ENCODING_OVERRIDE"] = "UTF-8";
            start.Environment.Remove("QT_PLUGIN_PATH");
            start.Environment.Remove("QT_QPA_PLATFORM_PLUGIN_PATH");
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new CliCheckException("CLI process start");
            try
            {
                var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
                foreach (var line in input) process.StandardInput.WriteLine(line);
                process.StandardInput.Close();
                process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
                var output = stdout.GetAwaiter().GetResult();
                _ = stderr.GetAwaiter().GetResult();
                return (process.ExitCode, output);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new CliCheckException("CLI command timed out"); }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(5000);
                }
            }
        }
        internal string Ok(string[] input, params string[] args)
        {
            var result = Run(input, args);
            Require(result.ExitCode == 0, "CLI command failed: " + args[0] + " (exit " + result.ExitCode + ")");
            return result.Output;
        }
        internal void CheckAttachment(string path, string credential, string entryPath, ArchiveAttachment attachment)
        {
            string output = Path.Combine(work, "attachment-" + Guid.NewGuid().ToString("N") + ".bin");
            try
            {
                Ok([credential], "attachment-export", "-q", path, entryPath, attachment.Name, output);
                var bytes = File.ReadAllBytes(output);
                try { Require(bytes.AsSpan().SequenceEqual(attachment.Data.Span), "external live attachment bytes"); }
                finally { CryptographicOperations.ZeroMemory(bytes); }
            }
            finally { File.Delete(output); }
        }
        internal XDocument Export(string path, string credential)
        {
            var xml = Ok([credential], "export", "-q", "--format", "xml", path);
            using var reader = XmlReader.Create(new StringReader(xml.TrimStart('\uFEFF')), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4 * 1024 * 1024 });
            return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }
    }
}
