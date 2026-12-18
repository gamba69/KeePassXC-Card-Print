using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using KeePassXCCardPrint.Archive;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint;

internal sealed record KpcPrintSetupResult(KpcPrintOptions Options,string? Credential);
internal sealed class KpcPrintSetupWindow : Window
{
    internal KpcPrintSetupWindow(string language,bool mixed,string[] names,double qrSize,CardAppearance? defaults=null,KpcPrintOptions? current=null,bool hasKey=false)
    {
        defaults ??= new CardAppearance();
        string L(string ru,string uk,string en)=>TemplateEditorLayout.L(language,ru,uk,en);
        Title=L("Параметры архивной печати","Параметри архівного друку","Archive print settings");
        Width=540;Height=620;MinWidth=360;MinHeight=300;ShowInTaskbar=false;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        PrintWindowIcons.Attach(this);AdaptiveViewport.LimitDialog(this);
        var root=new DockPanel();var body=new StackPanel{Spacing=7,Margin=new Thickness(12)};
        var footer=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(12)};
        var start=PrintDialogButtons.Create(L("Применить","Застосувати","Apply"),"check");
        var cancel=PrintDialogButtons.Create(L("Отмена","Скасувати","Cancel"),"cancel");
        footer.Children.Add(start);footer.Children.Add(cancel);DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        root.Children.Add(new ScrollViewer{Content=body});Content=root;
        TextBlock Text(string value)=>new(){Text=value,TextWrapping=TextWrapping.Wrap};
        CheckBox Check(string value,bool yes=false)=>new(){Content=value,IsChecked=yes};
        var scope=new ComboBox{ItemsSource=new[]{L("Полная запись","Повний запис","Full record"),L("Печатаемые поля","Друковані поля","Printed fields"),L("Выбранные поля","Вибрані поля","Selected fields")},SelectedIndex=ArchiveTemplateStyle.ScopeIndex(defaults),HorizontalAlignment=HorizontalAlignment.Stretch};
        var fields=new ListBox{ItemsSource=names,SelectionMode=SelectionMode.Multiple,MaxHeight=150,IsVisible=scope.SelectedIndex==2};
        body.Children.Add(Text(L("Состав архивируемых данных","Склад архівованих даних","Archive contents")));body.Children.Add(scope);body.Children.Add(fields);
        var fieldHint=Text(L("Выберите точные имена полей. Для каждой записи берутся только существующие поля; пустой выбор записи запрещён.","Виберіть точні імена полів. Для кожного запису беруться лише наявні поля; порожній вибір запису заборонено.","Choose exact field names. Each entry uses its existing selected fields; empty entry selections are refused."));fieldHint.IsVisible=scope.SelectedIndex==2;body.Children.Add(fieldHint);
        scope.SelectionChanged+=(_,_)=>fields.IsVisible=fieldHint.IsVisible=scope.SelectedIndex==2;
        var defaultNames=current?.Fields.ToArray()??ArchiveTemplateStyle.FieldNames(defaults);
        foreach(var name in names.Where(n=>defaultNames.Contains(n,StringComparer.Ordinal)))fields.SelectedItems?.Add(name);
        if(defaultNames.Any(n=>!names.Contains(n,StringComparer.Ordinal)))
            fieldHint.Text += " " + L("Часть имён из шаблона отсутствует в выбранных записях.","Частина імен із шаблону відсутня у вибраних записах.","Some template names are absent from the selected entries.");
        var attachment=Check(L("Вложения","Вкладення","Attachments"),defaults.ArchiveAttachments);var history=Check(L("История редакций","Історія редакцій","Entry history"),defaults.ArchiveHistory);var icons=Check(L("Пользовательские иконки в QR","Користувацькі іконки в QR","Custom icons in QR"),defaults.ArchiveCustomIcons);
        ToolTip.SetTip(icons,ArchiveTemplateStyle.Help("archive_custom_icons",language));
        body.Children.Add(attachment);body.Children.Add(history);body.Children.Add(icons);
        var duplex=Check(L("Двусторонняя печать","Двосторонній друк","Duplex printing"),defaults.DuplexEnabled);
        var one=Check(L("Одна запись на физической карточке","Один запис на фізичній картці","One record per physical card"),defaults.ArchiveOneRecord);
        one.IsEnabled=duplex.IsChecked==true;body.Children.Add(duplex);body.Children.Add(one);duplex.IsCheckedChanged+=(_,_)=>one.IsEnabled=duplex.IsChecked==true;
        var encrypted=Check(L("Шифрование архивных QR","Шифрування архівних QR","Encrypt archive QR codes"),current?.Encrypted==true);
        var anon=Check(L("Обезличивание архивных подписей","Знеособлення архівних підписів","Anonymize archive captions"),current?.Anonymize==true);
        var changePassword=Check(L("Изменить пароль восстановления","Змінити пароль відновлення","Change recovery password"));
        var pw=new TextBox{PasswordChar='●',PlaceholderText=L("Пароль восстановления","Пароль відновлення","Recovery password")};
        var confirm=new TextBox{PasswordChar='●',PlaceholderText=L("Повторите пароль","Повторіть пароль","Repeat password")};
        bool NeedsPassword()=>encrypted.IsChecked==true && (!hasKey || changePassword.IsChecked==true);
        void UpdateProtection()
        {
            bool enabled=encrypted.IsChecked==true;
            anon.IsEnabled=enabled;changePassword.IsVisible=enabled&&hasKey;
            pw.IsVisible=confirm.IsVisible=NeedsPassword();
            if(!NeedsPassword())pw.Text=confirm.Text="";
            if(!enabled){anon.IsChecked=false;changePassword.IsChecked=false;}
        }
        encrypted.IsCheckedChanged+=(_,_)=>UpdateProtection();
        changePassword.IsCheckedChanged+=(_,_)=>UpdateProtection();
        body.Children.Add(encrypted);body.Children.Add(changePassword);body.Children.Add(pw);body.Children.Add(confirm);body.Children.Add(anon);
        UpdateProtection();
        var warning=Text(mixed?L("Внимание: обычные карточки остаются открытыми даже при шифровании и обезличивании архивных QR.","Увага: звичайні картки залишаються відкритими навіть при шифруванні й знеособленні архівних QR.","Warning: ordinary cards remain readable even with encrypted and anonymized archive QR codes."):
            L("Без шифрования QR содержит открытые секреты. QR-профиль предварительный; сначала проверьте печать и сканирование.","Без шифрування QR містить відкриті секрети. QR-профіль попередній; спочатку перевірте друк і сканування.","Unencrypted QR codes contain readable secrets. QR profile is provisional; test printing and scanning first."));warning.Classes.Add("hint");body.Children.Add(warning);
        var captionWarning=Text(L("Шифрование QR не скрывает открытые подписи. Обезличивание скрывает название и дополнительные данные на архивных карточках.","Шифрування QR не приховує відкриті підписи. Знеособлення приховує назву й додаткові дані на архівних картках.","QR encryption does not hide visible captions. Anonymization hides entry titles and additional data on archive cards."));
        captionWarning.Classes.Add("hint");body.Children.Add(captionWarning);
        var storageHint=Text(L("Изменённые параметры печати запоминаются. Пароль восстановления и идентификаторы не сохраняются; для шифрования после открытия базы снова потребуется пароль.","Змінені параметри друку запам’ятовуються. Пароль відновлення та ідентифікатори не зберігаються; для шифрування після відкриття бази знову потрібен пароль.","Changed print settings are remembered. Recovery passwords and identifiers are not saved; encryption requires the password again after opening a vault."));
        storageHint.Classes.Add("hint");body.Children.Add(storageHint);
        var notice=Text("");notice.Classes.Add("hint");body.Children.Add(notice);
        start.Click+=(_,_)=>
        {
            bool enc=encrypted.IsChecked==true;
            if(NeedsPassword()&&(string.IsNullOrEmpty(pw.Text)||pw.Text!=confirm.Text)){notice.Text=L("Введите совпадающие непустые пароли.","Введіть однакові непорожні паролі.","Enter matching nonempty passwords.");return;}
            var chosen=(fields.SelectedItems?.OfType<string>()??[])
                .Concat(defaultNames.Where(n=>!names.Contains(n,StringComparer.Ordinal))).Distinct(StringComparer.Ordinal).ToArray();
            if(scope.SelectedIndex==2&&chosen.Length==0){notice.Text=L("Выберите поля.","Виберіть поля.","Select fields.");return;}
            if(!ArchivePrintPreferences.ValidFields(chosen)){notice.Text=L("Слишком большой список имён полей для сохранения настроек.","Занадто великий список імен полів для збереження налаштувань.","Field-name list is too large to save in preferences.");return;}
            var flags=(attachment.IsChecked==true?KpcSelectionFlags.Attachments:KpcSelectionFlags.None)|
                (history.IsChecked==true?KpcSelectionFlags.History:KpcSelectionFlags.None)|(icons.IsChecked==true?KpcSelectionFlags.CustomIcons:KpcSelectionFlags.None);
            var result=new KpcPrintSetupResult(new(duplex.IsChecked==true,one.IsChecked==true,anon.IsChecked==true,enc,qrSize,(KpcSelectionMode)scope.SelectedIndex,flags,chosen),NeedsPassword()?pw.Text:null);
            pw.Text=confirm.Text="";Close(result);
        };
        cancel.Click+=(_,_)=>Close((KpcPrintSetupResult?)null);
        Closed+=(_,_)=>{pw.Text=confirm.Text="";};
    }
}
