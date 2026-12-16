using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Rendering;

namespace KeePassXCCardPrint.Services;

// No entry title, field value, TOTP, password or KDBX path enters these files.
public sealed class PrintEntryState
{
    public Guid EntryId {get;set;}
    public bool Tracked {get;set;}
    public int TotalParts {get;set;}=1;
    public List<int> PrintedParts {get;set;}=[];
}
public sealed class PrintJobHistory
{
    public DateTime Utc {get;set;}
    public string Printer {get;set;}="";
    public string Mode {get;set;}="";
    public string Result {get;set;}="";
    public int Sheets {get;set;}
    public int CardCount {get;set;}
    public List<Guid> EntryIds {get;set;}=[];
}
public sealed class PrintTrackingData
{
    public int Version {get;set;}=1;
    public List<PrintEntryState> Entries {get;set;}=[];
    public List<PrintJobHistory> History {get;set;}=[];
}
[JsonSourceGenerationOptions(WriteIndented=true)]
[JsonSerializable(typeof(PrintTrackingData))]
internal partial class PrintTrackingJsonContext : JsonSerializerContext { }

public sealed class PrintTrackingLedger
{
    private readonly string _path;
    private readonly bool _inMemory;
    private readonly bool _readOnly;
    private readonly PrintTrackingData _data;
    private readonly Dictionary<Guid,PrintEntryState> _entries;
    public IReadOnlyList<PrintJobHistory> History => _data.History;

    public PrintTrackingLedger(Guid databaseRoot, bool inMemory = false, bool readOnly = false)
    {
        if(databaseRoot==Guid.Empty)throw new ArgumentException("Missing KDBX root ID.");
        _inMemory = inMemory; _readOnly = readOnly;
        // Demo mode has no file path at all. In particular, it must not load
        // or overwrite a real database's print history.
        var name=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(databaseRoot.ToString("D")))).ToLowerInvariant();
        _path=inMemory ? "" : Path.Combine(SettingsLocation.DirectoryPath,"print-tracking",name+".json");
        if(!inMemory && File.Exists(_path))
        {
            if(new FileInfo(_path).Length>2_000_000)throw new InvalidDataException("Слишком большой журнал печати.");
            _data=JsonSerializer.Deserialize(ConfigurationFile.ReadAllBytes(_path, 2_000_000),PrintTrackingJsonContext.Default.PrintTrackingData)
                ?? throw new InvalidDataException("Не удалось прочесть журнал печати.");
            if(_data.Version!=1)throw new InvalidDataException("Неизвестная версия журнала печати.");
        }
        else _data=new();
        _entries=new Dictionary<Guid,PrintEntryState>();
        foreach(var state in _data.Entries)
            if(state.EntryId!=Guid.Empty)_entries[state.EntryId]=state;
    }

    private PrintEntryState Entry(Guid id)
    {
        if(_entries.TryGetValue(id,out var state))return state;
        state=new PrintEntryState{EntryId=id};
        _entries.Add(id,state);
        _data.Entries.Add(state);
        return state;
    }

    public string Status(Guid id)
    {
        if(!_entries.TryGetValue(id,out var entry)||!entry.Tracked)return "—";
        if(entry.PrintedParts.Count==0)return "Не напечатана";
        return IsFullyPrinted(id) ? "Напечатана":"Частично";
    }
    public bool IsTracked(Guid id)=>_entries.TryGetValue(id,out var entry)&&entry.Tracked;
    // Typed status predicate; do not interpret translated/display text for filtering.
    public bool IsFullyPrinted(Guid id) => _entries.TryGetValue(id, out var entry) &&
        entry.Tracked && entry.PrintedParts.Count > 0 &&
        Enumerable.Range(1, Math.Max(1, entry.TotalParts)).All(entry.PrintedParts.Contains);

    // Demo fixtures are memory-only. Refuse to seed a real print journal even
    // if a caller accidentally passes a non-demo database identifier.
    internal void SeedDemoPartial(Guid id, int total, params int[] printed)
    {
        if (!_inMemory) throw new InvalidOperationException("Synthetic print tracking requires a demo ledger.");
        if (total is < 2 or > 64 || printed.Length == 0 ||
            printed.Any(number => number < 1 || number > total) ||
            printed.Distinct().Count() == total)
            throw new ArgumentOutOfRangeException(nameof(printed));
        var state = Entry(id);
        state.Tracked = true;
        state.TotalParts = total;
        state.PrintedParts = printed.Distinct().Order().ToList();
    }

    internal void SeedDemoHistory(Guid printedId, Guid partialId)
    {
        if (!_inMemory) throw new InvalidOperationException("Synthetic print history requires a demo ledger.");
        _data.History.Insert(0, new PrintJobHistory
        {
            Utc = DateTime.UtcNow, Printer = "DEMO · Virtual printer",
            Mode = "demo", Result = "demo", Sheets = 2, CardCount = 2,
            EntryIds = [printedId, partialId]
        });
    }

    public void Mark(Guid id,string action,int? partCount=null)
    {
        var entry=Entry(id);
        if(partCount is >=1 and <=64)entry.TotalParts=partCount.Value;
        switch(action)
        {
            case "exclude":entry.Tracked=false;break;
            case "unprinted":entry.Tracked=true;entry.PrintedParts.Clear();break;
            case "printed":entry.Tracked=true;
                entry.PrintedParts=Enumerable.Range(1,entry.TotalParts).ToList();break;
            default:throw new ArgumentOutOfRangeException(nameof(action));
        }
        Save();
    }
    public void Confirm(IReadOnlyList<CardPrintSheet> sheets,IReadOnlySet<int>? failures=null)
    {
        foreach(var sheet in sheets)
        foreach(var slot in sheet.Slots)
        {
            var card=slot.Card;
            if(card.IsArchive)continue;
            var part=sheet.Reverse ? card.Continuation : card.Front;
            if(part is null || failures?.Contains(slot.CardIndex)==true)continue;
            var entry=Entry(part.Record.Uuid);
            entry.Tracked=true;
            entry.TotalParts=Math.Max(entry.TotalParts,part.Total);
            if(!entry.PrintedParts.Contains(part.Number))entry.PrintedParts.Add(part.Number);
        }
        Save();
    }
    public void AppendHistory(string printer,string mode,string result,IReadOnlyList<CardPrintSheet> sheets)
    {
        if(sheets.SelectMany(s=>s.Slots).All(s=>s.Card.ArchiveFront?.Calibration is not null))return;
        var ids=sheets.SelectMany(s=>s.Slots).Where(s=>!s.Card.IsArchive).Select(s=>s.Card.Front.Record.Uuid)
            .Distinct().ToList();
        _data.History.Insert(0,new PrintJobHistory
        {
            Utc=DateTime.UtcNow,Printer=printer,Mode=mode,Result=result,
            Sheets=sheets.Select(s=>s.SheetNumber).Distinct().Count(),
            CardCount=sheets.SelectMany(s=>s.Slots).Select(s=>s.CardIndex).Distinct().Count(),
            EntryIds=ids
        });
        if(_data.History.Count>150)_data.History.RemoveRange(150,_data.History.Count-150);
        Save();
    }
    internal void Project(KpcMetadataState? state)
    {
        if (!_readOnly) return;
        _entries.Clear(); _data.Entries.Clear(); _data.History.Clear();
        if (state is null) return;
        foreach (var record in state.Records)
        {
            if (record.Ordinary is not { } ordinary) continue;
            var row = Entry(record.EntryUuid);
            row.Tracked = ordinary.Tracked; row.TotalParts = ordinary.TotalParts;
            row.PrintedParts = ordinary.PrintedParts.ToList();
        }
    }
    private void Save()
    {
        if (_inMemory || _readOnly) return;
        byte[] json=JsonSerializer.SerializeToUtf8Bytes(_data,PrintTrackingJsonContext.Default.PrintTrackingData);
        ConfigurationFile.Write(_path, json);
    }
}
