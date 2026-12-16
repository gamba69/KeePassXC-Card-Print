using Avalonia.Media.Imaging;
using Avalonia.Platform;
using System.Security.Cryptography;
using KeePassXC.Kdbx;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Platforms;

namespace KeePassXCCardPrint.Services;

public sealed record VaultCredentials(string Path, string Password, string? KeyFile, bool UseYubiKey,
                                     int YubiSlot, bool YubiShortChallenge, string? YubiSerial);

public interface IKdbxReader
{
    Task<VaultSnapshot> ReadAsync(VaultCredentials input, Action<string>? status = null);
}

public sealed class KdbxVaultReader : IKdbxReader
{
    private readonly ISecurityKeyService? _securityKeys;

    public KdbxVaultReader() { }
    internal KdbxVaultReader(ISecurityKeyService securityKeys) => _securityKeys = securityKeys;

    public Task<VaultSnapshot> ReadAsync(VaultCredentials input, Action<string>? status = null)
        => Task.Run(() => Read(input, status));

    internal CompositeKey CreateCompositeKey(VaultCredentials input, Action<string>? status,
        out KdbxChallengeResponseAdapter? provider)
    {
        if (!File.Exists(input.Path))
            throw new VaultOpenException("DB_MISSING", "Файл базы KDBX не найден.");
        if (!string.IsNullOrWhiteSpace(input.KeyFile) && !File.Exists(input.KeyFile))
            throw new VaultOpenException("KEY_MISSING", "Файл-ключ не найден.");
        if (string.IsNullOrEmpty(input.Password) && string.IsNullOrWhiteSpace(input.KeyFile) && !input.UseYubiKey)
            throw new VaultOpenException("NO_KEY", "Укажите пароль, файл-ключ или YubiKey.");

        var key = new CompositeKey();
        try
        {
            try
            {
                if (!string.IsNullOrEmpty(input.Password)) key.AddPassword(input.Password);
            }
            catch (KdbxException ex) { throw KdbxOpenErrorClassifier.FromCode(ex.Code); }
            if (!string.IsNullOrWhiteSpace(input.KeyFile))
            {
                status?.Invoke("Проверка файла-ключа…");
                // Keep the existing application size policy; the library validates and composes the key.
                if (new FileInfo(input.KeyFile).Length is < 1 or > 64L * 1024 * 1024)
                    throw new VaultOpenException("KEY_SIZE", "Файл-ключ пустой или слишком большой (более 64 МБ).");
                try { key.AddKeyFile(input.KeyFile); }
                catch (KdbxException ex)
                {
                    if (ex.Code == KdbxErrorCode.Credential)
                        throw new VaultOpenException("KEY_XML", "Некорректный файл-ключ или неподдерживаемый формат ключа.");
                    throw KdbxOpenErrorClassifier.FromCode(ex.Code);
                }
            }

            provider = null;
            if (input.UseYubiKey)
            {
                provider = new KdbxChallengeResponseAdapter(_securityKeys ?? PlatformServices.Current.SecurityKeys,
                    input.YubiSlot, input.YubiShortChallenge, input.YubiSerial, status);
                key.AddChallengeResponse(provider);
            }
            return key;
        }
        catch { key.Dispose(); throw; }
    }

    internal Task<VaultSnapshot> ReadWithTrackingAsync(VaultCredentials input, Action<string>? status = null)
        => Task.Run(() => Read(input, status, tracking: true));

    private VaultSnapshot Read(VaultCredentials input, Action<string>? status, bool tracking = false)
    {
        string source = Path.GetFullPath(input.Path);
        var key = CreateCompositeKey(input with { Path = source }, status, out var provider);
        bool transferred = false;
        try
        {
            var snapshot = ReadCore(input, status, source, key, provider);
            if (tracking && OperatingSystem.IsWindows() && snapshot.MetadataBinding is { } binding)
            {
                try
                {
                    var store = KpcPendingStore.Local();
                    var state = snapshot.PrintMetadata.State;
                    if (!snapshot.PrintMetadata.Unavailable)
                    {
                        try
                        {
                            if (store.Read(binding.Source) is { Phase: KpcPendingPhase.Ready } pending)
                                state = KpcPendingChanges.Reconcile(pending, binding.Source, binding.Root, state, binding.FileHash(), out _);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException or System.Text.Json.JsonException or ArgumentException or InvalidOperationException)
                        { state = snapshot.PrintMetadata.State; } // pending still handled by the writer
                    }
                    using var verification = KpcVerificationKey.TryLocal(create: !snapshot.PrintMetadata.Unavailable);
                    var freshness = KpcFreshnessIndex.Capture(snapshot.Archive, snapshot.RootUuid, snapshot.Records, state, verification);
                    snapshot.OutputTracking = new KpcOutputTracking(binding, key, store, freshness: freshness);
                    transferred = true;
                }
                catch { snapshot.ReleaseArchive(); throw; }
            }
            return snapshot;
        }
        finally { if (!transferred) key.Dispose(); }
    }
    private VaultSnapshot ReadCore(VaultCredentials input, Action<string>? status, string source,
        CompositeKey key, KdbxChallengeResponseAdapter? provider)
    {
        status?.Invoke("Чтение базы KDBX…");
        // Read-only: never call Save() or SaveAs() on the user's source database.
        // Deny source writes/deletion while capturing the authenticated open
        // binding. This is a read guard, not a qualified commit access mode.
        using var guard = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var database = new KdbxDatabase(source, key);
        try { database.Open(); }
        catch (KdbxException ex)
        {
            if (ex.Code == KdbxErrorCode.Credential && provider?.DeviceFailed == true)
                throw new VaultOpenException("YUBI_DEVICE", "YubiKey недоступен, выбран неверный слот или операция не выполнена.");
            throw KdbxOpenErrorClassifier.FromCode(ex.Code);
        }
        catch (CryptographicException) { throw KdbxOpenErrorClassifier.CredentialsRejected(); }
        // Use the settings of the successfully opened database; do not reread its header.
        var security = KdbxHeaderInfo.FromSettings(database.Settings);
        var databaseName = CleanDisplayName(database.Metadata.Name, input.Path);
        var metadata = KpcMetadataRead.Capture(database.RootGroup.Uuid, database.Metadata.CustomData);
        var binding = new KpcMetadataBinding(source, database.RootGroup.Uuid, metadata, KpcMetadataBinding.HashOpenFile(guard));
        var recordList = new List<VaultRecord>();
        var archive = KdbxArchiveCapture.Capture(database);
        try
        {
            var recycle = database.GetRecycleBin()?.Uuid;
            var icons = database.Metadata.CustomIcons.ToDictionary(i => i.Uuid, i => i.Data);
            foreach (var group in database.RootGroup.Groups)
                Visit(group, "", recycle, icons, recordList);
            foreach (var entry in database.RootGroup.Entries)
                AddEntry(entry, "", database.RootGroup, icons, recordList);
            status?.Invoke($"Прочитано записей: {recordList.Count}");
            return new VaultSnapshot
            {
                RootUuid = database.RootGroup.Uuid,
                PrintMetadata = metadata,
                MetadataBinding = binding,
                DisplayName = databaseName,
                CipherName = security.Cipher,
                KdfName = security.Kdf,
                GroupCount = database.RootGroup.Groups.Sum(g => CountGroups(g, recycle)),
                FormatVersion = database.Version.ToString(),
                Records = recordList,
                Archive = archive
            };
        }
        catch
        {
            archive.Dispose();
            foreach (var record in recordList)
            {
                if (record.CustomIconPng is { } bytes) CryptographicOperations.ZeroMemory(bytes);
                if (record.IconImageOwned) record.IconImage?.Dispose();
                if (record.GroupIconImageOwned) record.GroupIconImage?.Dispose();
                record.AdditionalFields.Clear();
            }
            throw;
        }
    }

    private static int CountGroups(Group group, Guid? recycle)
    {
        // The invisible root and the recycle-bin subtree are not counted.
        if (group.Uuid == recycle) return 0;
        return 1 + group.Groups.Sum(child => CountGroups(child, recycle));
    }

    private static string CleanDisplayName(string? metadataName, string filePath)
    {
        var name = string.IsNullOrWhiteSpace(metadataName)
            ? Path.GetFileNameWithoutExtension(filePath)
            : metadataName;
        // Do not let control characters from KDBX metadata disrupt the footer.
        var cleaned = new string((name ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return cleaned.Length == 0 ? "KDBX" : cleaned;
    }

    private static void Visit(Group group, string parent, Guid? recycle,
                              Dictionary<Guid, byte[]> icons, List<VaultRecord> output)
    {
        if (group.Uuid == recycle) return;
        var path = string.IsNullOrEmpty(parent) ? group.Name : parent + "/" + group.Name;
        foreach (var entry in group.Entries) AddEntry(entry, path, group, icons, output);
        foreach (var child in group.Groups) Visit(child, path, recycle, icons, output);
    }

    private static void AddEntry(Entry entry, string group, Group parentGroup, Dictionary<Guid, byte[]> icons,
                                 List<VaultRecord> output)
    {
        var extra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in entry.Strings)
            if (pair.Key is not ("Title" or "UserName" or "Password" or "URL" or "Notes"))
                extra[pair.Key] = pair.Value.Value;
        // KeePassXC stores browser-integration URLs as KP2A_URL, KP2A_URL_1, etc.
        // Keep them distinct; the mapping selects the source at layout time.
        int extraUrlCandidateCount = extra.Keys.Count(UrlSourceSelector.IsAdditionalUrlAttribute);
        var extraUrls = UrlSourceSelector.ExtractAdditionalUrls(extra);
        foreach (var key in extra.Keys.Where(UrlSourceSelector.IsAdditionalUrlAttribute).ToArray())
            extra.Remove(key);
        var iconBytes = icons.GetValueOrDefault(entry.CustomIconUuid);
        var image = RecordIconImages.Get(entry.IconId, iconBytes, out var imageOwned);
        var groupBytes = icons.GetValueOrDefault(parentGroup.CustomIconUuid);
        var groupImage = RecordIconImages.Get(parentGroup.IconId == 0 ? 27 : parentGroup.IconId,
                                               groupBytes, out var groupImageOwned);
        output.Add(new VaultRecord
        {
            Uuid = entry.Uuid, Group = group, Title = entry.Title,
            UserName = entry.UserName, Password = entry.Password, Url = entry.Url, AdditionalUrls = extraUrls, AdditionalUrlCandidateCount = extraUrlCandidateCount,
            Notes = entry.Notes, IconId = entry.IconId, CustomIconUuid = entry.CustomIconUuid,
            CustomIconPng = iconBytes is null ? null : (byte[])iconBytes.Clone(),
            IconImage = image, IconImageOwned = imageOwned,
            GroupIconId = parentGroup.IconId, GroupCustomIconUuid = parentGroup.CustomIconUuid,
            GroupIconImage = groupImage, GroupIconImageOwned = groupImageOwned,
            AdditionalFields = OtpFieldParser.Normalize(extra),
            HasAttachments = entry.Binaries.Count != 0
        });
    }
}


// Classify by the library's stable error codes, never by exception text.
internal static class KdbxOpenErrorClassifier
{
    private const string WrongCredentials =
        "Неверный мастер-пароль или другой компонент ключа (файл-ключ / YubiKey). " +
        "Если данные верны, проверьте целостность KDBX.";

    internal static VaultOpenException CredentialsRejected()
        => new("INVALID_CREDENTIALS", WrongCredentials);

    internal static VaultOpenException FromCode(KdbxErrorCode code) => code switch
    {
        KdbxErrorCode.Authentication or KdbxErrorCode.Credential => CredentialsRejected(),
        KdbxErrorCode.Integrity => new("KDBX_INTEGRITY", "Не совпала контрольная сумма KDBX. Файл, возможно, повреждён."),
        KdbxErrorCode.Format => new("KDBX_FORMAT", "Ошибка структуры KDBX; возможны повреждение или несовместимость библиотеки чтения."),
        KdbxErrorCode.ResourceLimit => new("KDBX_LIMIT", "Превышен безопасный лимит ресурсов при чтении KDBX или файла-ключа."),
        KdbxErrorCode.Conflict => new("KDBX_CONFLICT", "Конфликт доступа к KDBX. Повторите операцию после её завершения."),
        _ => new("KDBX_READER", "Библиотека KDBX не смогла прочитать базу. Возможна неподдерживаемая особенность формата.")
    };
}

// The library owns KDBX 3/4 challenge selection and key composition. The host
// performs device I/O only and returns the raw 20-byte response (not its hash).
internal sealed class KdbxChallengeResponseAdapter(ISecurityKeyService device, int slot,
    bool shortChallenge, string? serial, Action<string>? status) : IKdbxChallengeResponseProvider
{
    internal bool DeviceFailed { get; private set; }

    public bool TryRespond(ReadOnlySpan<byte> challenge, Span<byte> response, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DeviceFailed = false;
        response.Clear();
        if (response.Length != 20 || challenge.Length is < 1 or > 64)
        {
            DeviceFailed = true;
            return false;
        }
        status?.Invoke("Ожидание YubiKey; при необходимости коснитесь ключа…");
        var seed = challenge.ToArray();
        byte[]? result = null;
        try
        {
            result = device.ComputeChallengeResponse(seed, slot, shortChallenge, serial);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.Length != response.Length)
            {
                DeviceFailed = true;
                return false;
            }
            result.AsSpan().CopyTo(response);
            status?.Invoke("Чтение базы KDBX…");
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            DeviceFailed = true;
            response.Clear();
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(seed);
            if (result is not null) CryptographicOperations.ZeroMemory(result);
        }
    }
}

// Self-contained icon pictograms are embedded as application resources;
// standard icons do not require external KeePassXC files or runtime network access.
internal static class RecordIconImages
{
    private static readonly Dictionary<int, Bitmap> Cache = new();
    private static readonly object CacheLock = new();

    internal static Bitmap? Get(int standardId, byte[]? customPng, out bool owned)
    {
        owned = false;
        if (customPng is { Length: > 0 and < 8_000_000 })
        {
            try
            {
                using var stream = new MemoryStream(customPng, writable: false);
                var bitmap = new Bitmap(stream);
                if ((long)bitmap.PixelSize.Width * bitmap.PixelSize.Height <= 2_000_000)
                {
                    owned = true;
                    return bitmap;
                }
                bitmap.Dispose();
            }
            catch (Exception) { /* Fall back to the embedded standard icon. */ }
        }
        standardId = Math.Clamp(standardId, 0, 68);
        lock (CacheLock)
        {
            if (Cache.TryGetValue(standardId, out var existing)) return existing;
            try
            {
                var uri = new Uri($"avares://KeePassXCCardPrint/assets/icons/standard-{standardId:00}.png");
                using var stream = AssetLoader.Open(uri);
                var bitmap = new Bitmap(stream);
                Cache[standardId] = bitmap;
                return bitmap;
            }
            catch (Exception) { return null; }
        }
    }
}
