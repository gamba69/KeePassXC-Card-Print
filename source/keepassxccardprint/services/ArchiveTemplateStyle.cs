using KeePassXCCardPrint.Archive;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Rendering;

namespace KeePassXCCardPrint.Services;

internal static class ArchiveTemplateStyle
{
    internal static int ScopeIndex(CardAppearance a) => a.ArchiveScope switch { "printed" => 1, "selected" => 2, _ => 0 };
    internal static string[] FieldNames(CardAppearance a) => (a.ArchiveFieldNames ?? "")
        .Split(';', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToArray();

    internal static string? Help(string key, string language)
    {
        string L(string ru,string uk,string en) => TemplateEditorLayout.L(language,ru,uk,en);
        return key switch
        {
            "archive_scope" => L("Состав двоичных данных по умолчанию. Можно изменить при формировании архива.","Типовий склад двійкових даних. Можна змінити під час формування архіву.","Default binary contents. May be overridden when preparing the archive."),
            "archive_field_names" => L("Точные исходные имена через точку с запятой, без добавочных пробелов. Список в задании позволяет выбрать и нестандартные имена.","Точні початкові імена через крапку з комою, без додаткових пробілів. Список у завданні дозволяє вибрати й нестандартні імена.","Exact original names separated by semicolons, without extra spaces. The job list also supports unusual names."),
            "archive_attachments" or "archive_history" => L("Включить в двоичный архив по умолчанию. Это может увеличить число QR-фрагментов.","Типово включати до двійкового архіву. Це може збільшити кількість QR-фрагментів.","Include in the binary archive by default. This can increase the number of QR fragments."),
            "archive_custom_icons" => L("Включить исходные изображения иконок в QR для восстановления. Это может существенно увеличить число фрагментов. На отображение иконок в шапке не влияет.","Включити вихідні зображення іконок у QR для відновлення. Це може істотно збільшити кількість фрагментів. На відображення іконок у шапці не впливає.","Include original icon images in QR data for recovery. This may substantially increase the fragment count. It does not affect icons in the printed header."),
            "archive_one_record" => L("Параметр раскладки нового задания. Можно изменить при формировании архива.","Параметр розкладки нового завдання. Можна змінити під час формування архіву.","Layout default for a new job. May be overridden when preparing the archive."),
            "archive_show_username" or "archive_show_url" or "archive_show_modified" => L("Открытая подпись на бумаге, не часть настройки состава QR. При обезличивании скрывается. Защищённые и не включённые в архив поля не выводятся.","Відкритий підпис на папері, не параметр складу QR. При знеособленні приховується. Захищені й не включені до архіву поля не виводяться.","Visible paper caption, independent of QR contents. Hidden by anonymization. Protected and excluded fields are never printed here."),
            "archive_show_qr_info" => L("Показывать версию QR и уровень коррекции ошибок; обязательный номер фрагмента и идентификатор стороны остаются всегда.","Показувати версію QR та рівень корекції помилок; обов’язковий номер фрагмента й ідентифікатор боку залишаються завжди.","Show QR version and error correction level. The mandatory fragment number and physical side identity are always visible."),
            _ => null
        };
    }

    // The shared header/footer measure is used before encoding any fragments.
    // A single job profile must fit every selected heading without changing scale.
    internal static double Padding(CardAppearance a) => Math.Max(2, Math.Clamp(a.PaddingMm,0,15));
    internal const double GapMm = 1.0;
    internal static double OpenCaptionSize(CardAppearance a) => Math.Clamp(a.LabelSizePt * CardLayoutEngine.DensityScale(a),2,18);
    // Keep mandatory identifiers readable, but do not silently round 5.5 pt to 6 pt.
    internal static double CaptionSize(CardAppearance a) => Math.Max(5,OpenCaptionSize(a));
    internal static int OptionalRows(CardAppearance a) => (a.ArchiveShowUserName?1:0)+(a.ArchiveShowUrl?1:0);
    internal static double OpenDataBlockMm(CardAppearance a) => OptionalRows(a)==0?0:RowMm(a)*OptionalRows(a)+GapMm;
    internal static double RowMm(CardAppearance a) => Math.Max(4.5,CaptionSize(a)*CardLayoutEngine.MmPerPoint*1.55+1);
    internal static double HeaderMm(CardAppearance a,VaultRecord heading,bool anonymized) =>
        CardHeaderLayout.Measure(a,heading,"DATA",anonymized).ContentY;
    internal static double FooterMm(CardAppearance a) => a.FooterBottomInsetMm+a.FooterHeightMm+.9;
    internal static double CaptionBlockMm(CardAppearance a) => OpenDataBlockMm(a)+GapMm+RowMm(a)*(1+(a.ArchiveShowQrInfo?1:0));
    internal static KpcQrProfile Profile(CardAppearance a,double preferred,int density,IEnumerable<VaultRecord>? headings=null,bool anonymized=false)
    {
        double header=(headings??[new VaultRecord{Title="Archive"}]).Select(r=>HeaderMm(a,r,anonymized)).DefaultIfEmpty(0).Max();
        return KpcQrProfile.Resolve(a.WidthMm,a.HeightMm,preferred,density,Padding(a),
            Math.Max(28,header+FooterMm(a)+CaptionBlockMm(a)));
    }

    private static string VisibleField(ArchiveRecord entry,KpcSelection selection,string name)
    {
        if(selection.Mode!=KpcSelectionMode.Full && !(selection.FieldNames?.Contains(name,StringComparer.Ordinal)??false))return "";
        var field=entry.Fields.FirstOrDefault(f=>f.Name==name);
        return field is not null && !field.IsProtected ? KpcPrintPlan.CleanLabel(field.Value) : "";
    }

    // This deliberately narrow projection contains no original UUID, secret
    // values or auth attributes. Archive badges describe DATA, never TOTP etc.
    internal static VaultRecord HeaderRecord(ArchiveDatabase source,ArchiveRecord entry,ArchiveGroup[] path,
        KpcSelection selection,bool anonymized,Guid recordId)
    {
        string fallback=KpcPrintedSide.ShortId(recordId);
        if(anonymized)return new VaultRecord{Uuid=recordId,Title=fallback};
        var title=VisibleField(entry,selection,"Title");
        // Match the ordinary record list: relative group path, no database root.
        // Do not alter the typed source path used by the recovery payload.
        var group=KpcPrintPlan.CleanLabel(string.Join("/",path.Where(g=>g.Uuid!=source.RootUuid).Select(g=>g.Name)));
        // Header decoration and recoverable QR contents are independent.
        // The renderer still obeys the common template's icon settings; the
        // anonymized branch above never retains or displays source icons.
        byte[]? icon=null;
        if(entry.CustomIconUuid!=Guid.Empty)
            icon=source.Metadata.CustomIcons.FirstOrDefault(i=>i.Uuid==entry.CustomIconUuid)?.Data.ToArray();
        return new VaultRecord{Uuid=recordId,Title=string.IsNullOrWhiteSpace(title)?fallback:title,
            Group=group,IconId=entry.IconId,CustomIconPng=icon};
    }

    // Filter the typed source before URL selection: an excluded or protected
    // KP2A_URL must never become a visible fallback. Formatting is paper-only.
    internal static string PrintableUrl(ArchiveRecord entry,KpcSelection selection,FieldRule rule)
    {
        var visible=entry.Fields.Where(f=>!f.IsProtected && (selection.Mode==KpcSelectionMode.Full ||
            (selection.FieldNames?.Contains(f.Name,StringComparer.Ordinal)??false))).ToArray();
        var urls=new VaultRecord
        {
            Url=visible.FirstOrDefault(f=>f.Name=="URL")?.Value??"",
            AdditionalUrls=UrlSourceSelector.ExtractAdditionalUrls(visible.Select(f=>new KeyValuePair<string,string>(f.Name,f.Value)))
        };
        return CardLayoutEngine.DisplayUrl(UrlSourceSelector.Resolve(urls,rule.UrlSource),rule.UrlMode);
    }

    internal static string[] Captions(CardAppearance? a,bool anonymized,ArchiveRecord entry,ArchiveGroup[] path,KpcSelection selection,
        IReadOnlyDictionary<string,FieldRule>? mapping=null)
    {
        if(a is null || anonymized) return [];
        var values=new List<string>(2);
        void Add(string value) { value=KpcPrintPlan.CleanLabel(value); if(!string.IsNullOrWhiteSpace(value))values.Add(value); }
        if(a.ArchiveShowUserName)Add(VisibleField(entry,selection,"UserName"));
        if(a.ArchiveShowUrl)
        {
            var rule=mapping is not null && mapping.TryGetValue("URL",out var configured)?configured:FieldMappingDefaults.Infer("URL");
            Add(PrintableUrl(entry,selection,rule));
        }
        return values.ToArray();
    }

    internal static DateTime? ModificationDate(CardAppearance? a,bool anonymized,ArchiveRecord entry) =>
        a?.ArchiveShowModified==true && !anonymized?entry.Times.LastModificationTime:null;
}
