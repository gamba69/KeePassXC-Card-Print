using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FluentIcons.Common;
using KeePassXCCardPrint.Services;
using KeePassXCCardPrint.ViewModels;
using QRCoder;

namespace KeePassXCCardPrint;

internal static class ScannerResultDialog
{
    private static uint _ownedClipboardSequence;
    internal static void ClearOwnedClipboard() => ScannerNative.TryClearClipboard(_ownedClipboardSequence);
    internal static string T(string ru, string uk, string en) => Localizer.ResolveLanguage(UiText.Language) switch { "en" => en, "uk" => uk, _ => ru };

    internal sealed class ResultPanel(Control content,System.Action dispose) : IDisposable
    {
        internal Control Content {get;}=content;
        public void Dispose()=>dispose();
    }
    // The caller transfers an independently owned payload to this panel.
    internal static ResultPanel CreatePanel(Window owner, ScannerPayload p, UiSettings settings,
        ScannerQrQuality? quality,long? scanMilliseconds,System.Action<bool> actionState)
    {
        var title = p.Kind switch
        {
            ScannerKind.Totp => T("Одноразовый пароль (TOTP)", "Одноразовий пароль (TOTP)", "One-time password (TOTP)"),
            ScannerKind.Passkey => "Passkey",
            ScannerKind.Url => T("Веб-адрес", "Вебадреса", "Web address"),
            ScannerKind.Binary => T("Бинарные данные", "Двійкові дані", "Binary data"),
            ScannerKind.Calibration => T("Тестовый QR распознан","Тестовий QR розпізнано","Test QR recognized"),
            _ => T("Текстовые данные", "Текстові дані", "Text data")
        };
        var root = new DockPanel { LastChildFill = true };
        var actions = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        // Equal margins on every action allow wrapping without unequal row heights.
        // Outer padding plus the 3-DIP button margin matches the content card's 12-DIP inset.
        var footer = new Border { Child = actions, Padding = new Thickness(9,6) }; footer.Classes.Add("app-footer");
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        var stack = new StackPanel { Spacing = 8 };
        var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        heading.Children.Add(ActionIconVectors.Create(p.Kind switch { ScannerKind.Totp => Icon.Clock, ScannerKind.Passkey => Icon.Key, ScannerKind.Url => Icon.Link, _ => Icon.DocumentOnePage }, 20));
        heading.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        stack.Children.Add(heading);
        if(p.Calibration is { } test)
        {
            stack.Children.Add(new TextBlock{Text=test.Caption(settings.Language),TextWrapping=TextWrapping.Wrap,FontWeight=FontWeight.SemiBold});
            stack.Children.Add(new Expander{Header=T("Технические подробности","Технічні подробиці","Technical details"),IsExpanded=false,
                Content=new TextBlock{Text=test.Technical+" · "+T("Данные проверены","Дані перевірено","Payload verified"),TextWrapping=TextWrapping.Wrap}});
        }
        if(quality is {Decoded:true} q)
        {
            var details=new StackPanel{Spacing=6};
            var label=new StackPanel{Orientation=Orientation.Horizontal,Spacing=5};
            label.Children.Add(ActionIconVectors.Create(Icon.QrCode,16));
            label.Children.Add(new TextBlock{Text=T("Качество распознанного QR","Якість розпізнаного QR","Recognized QR quality"),FontWeight=FontWeight.SemiBold,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center});details.Children.Add(label);
            // Two equal-width metric groups; shared row heights keep both sides aligned.
            var measurements=new Grid{ColumnDefinitions=new ColumnDefinitions("*,*"),ColumnSpacing=16,RowSpacing=4};
            for(int i=0;i<(scanMilliseconds.HasValue?4:3);i++)measurements.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            void Measure(int column,int index,string name,string value)
            {
                var row=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),ColumnSpacing=6};
                row.Children.Add(new TextBlock{Text=name,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center});
                var v=new TextBlock{Text=value,TextAlignment=TextAlignment.Right,VerticalAlignment=VerticalAlignment.Center};
                Grid.SetColumn(v,1);row.Children.Add(v);Grid.SetColumn(row,column);Grid.SetRow(row,index);measurements.Children.Add(row);
            }
            Measure(0,0,T("Модуль","Модуль","Module"),$"{q.ModulePixels:F1} px");
            Measure(0,1,T("Сторона QR (оценка)","Сторона QR (оцінка)","QR side (estimate)"),$"{q.SidePixels:F0} px");
            Measure(0,2,T("Матрица QR","Матриця QR","QR matrix"),$"{q.Modules} × {q.Modules}"+(q.EstimatedDimension?" · "+T("оценка","оцінка","estimate"):""));
            Measure(1,0,T("Резкость","Різкість","Detail"),$"{q.Detail:F1}");
            Measure(1,1,T("Контраст","Контраст","Contrast"),$"{q.Contrast}");
            Measure(1,2,T("Яркость","Яскравість","Brightness"),$"{q.Light:F0}");
            if(scanMilliseconds is long ms)Measure(0,3,T("Время поиска","Час пошуку","Scan time"),$"{ms} ms");
            details.Children.Add(measurements);
            var measurementCard=new Border{Padding=new Thickness(8),Child=details};measurementCard.Classes.Add("settings-card");stack.Children.Add(p.Calibration is null?measurementCard:new Expander{Header=T("Измерения сканера","Вимірювання сканера","Scanner measurements"),IsExpanded=false,Content=measurementCard});
        }
        var card = new Border { Margin = new Thickness(0), Padding = new Thickness(9), Child = stack }; card.Classes.Add("settings-card");
        root.Children.Add(new ScrollViewer { Content = card, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto });
        var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        void Feedback(string text){feedback.Text=text;feedback.IsVisible=!string.IsNullOrEmpty(text);}
        Button ResultButton(string text,Icon icon)
        {
            var button=PrintDialogButtons.Create(text,ActionIconVectors.Create(icon,16));
            button.Margin=new Thickness(3);
            return button;
        }
        bool disposed=false,running=false;
        DispatcherTimer? timer = null;
        Bitmap? qrBitmap = null;
        var secretBoxes = new List<TextBox>();
        var secretTexts = new List<TextBlock>();
        void Action(string text, Icon icon, Func<Task> act)
        {
            var b = ResultButton(text,icon);
            b.Click += async (_, _) =>
            {
                if(disposed||running)return;
                running=true;actions.IsEnabled=false;actionState(true);
                try { await act(); }
                catch { if(!disposed)Feedback(T("Не удалось выполнить операцию.", "Не вдалося виконати операцію.", "The operation could not be completed.")); }
                finally
                {
                    running=false;actionState(false);
                    if(disposed)p.Dispose();else actions.IsEnabled=true;
                }
            };
            actions.Children.Add(b);
        }
        void Row(string label, string value)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*"), ColumnSpacing = 8 };
            grid.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
            var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(text, 1); grid.Children.Add(text); stack.Children.Add(grid); secretTexts.Add(text);
        }
        TextBox Reveal(string value, bool hidden, double maxHeight = 180)
        {
            var box = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MaxHeight = maxHeight, Text = hidden ? "••••••••••••" : value };
            secretBoxes.Add(box); stack.Children.Add(box);
            var toggle = new CheckBox { Content = T("Показать данные", "Показати дані", "Show data"), IsChecked = !hidden };
            toggle.IsCheckedChanged += (_, _) => box.Text = toggle.IsChecked == true ? value : "••••••••••••";
            stack.Children.Add(toggle);
            return box;
        }
        async Task Copy(string value)
        {
            if (disposed||owner.Clipboard is not { } clipboard) return;
            await clipboard.SetTextAsync(value);
            uint sequence = ScannerNative.GetClipboardSequenceNumber();
            _ownedClipboardSequence = sequence;
            if(disposed){ScannerNative.TryClearClipboard(sequence);return;}
            _ = ClearClipboardLater(sequence, Math.Clamp(settings.ScannerClipboardSeconds, 5, 300));
            Feedback(T("Скопировано. Буфер будет очищен автоматически.", "Скопійовано. Буфер буде очищено автоматично.", "Copied. Clipboard will be cleared automatically."));
        }
        async Task Save(string extension, byte[] bytes)
        {
            if(disposed||!await AppConfirmations.ConfirmSecretFileAsync(owner, UiText.Language, false)||disposed)return;
            var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = T("Сохранить данные", "Зберегти дані", "Save data"), SuggestedFileName = "scan." + extension,
                DefaultExtension = extension, FileTypeChoices = [new FilePickerFileType(extension.ToUpperInvariant()) { Patterns = ["*." + extension] }]
            });
            if (file is null||disposed) return;
            await using var stream = await file.OpenWriteAsync();
            if(disposed)return;
            if (stream.CanSeek) stream.SetLength(0);
            await stream.WriteAsync(bytes);
            Feedback(T("Файл сохранён.", "Файл збережено.", "File saved."));
        }
        switch (p.Kind)
        {
            case ScannerKind.Calibration: break; // no save/copy/open or credential actions
            case ScannerKind.Totp:
            {
                Row(T("Сервис", "Сервіс", "Issuer"), p.Issuer);
                Row(T("Учётная запись", "Обліковий запис", "Account"), p.Account);
                var code = new TextBlock { FontSize = 34, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
                secretTexts.Add(code); stack.Children.Add(code);
                var progress = new ProgressBar { Minimum = 0, Maximum = p.Period, Height = 5 }; stack.Children.Add(progress);
                var countdown = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center }; stack.Children.Add(countdown);
                void Tick()
                {
                    long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds(); int left = p.Period - (int)(now % p.Period);
                    code.Text = p.Code(now); progress.Value = left;
                    countdown.Text = T("До следующего кода", "До наступного коду", "Next code in") + ": " + left + " s";
                }
                timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) }; timer.Tick += (_, _) => Tick(); Tick(); timer.Start();
                Row(T("Алгоритм", "Алгоритм", "Algorithm"), p.Algorithm + (p.Steam ? " / Steam" : ""));
                Row(T("Длина", "Довжина", "Length"), p.Digits.ToString());
                Row(T("Период", "Період", "Period"), p.Period + " s");
                Reveal(p.Text, settings.ScannerHideSecrets, 100);
                var qr = new Image { Width = 220, Height = 220, IsVisible = false, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center };
                stack.Children.Add(qr);
                Action(T("Показать / скрыть QR", "Показати / приховати QR", "Show / hide QR"), Icon.QrCode, () =>
                {
                    if (qr.IsVisible) { qr.IsVisible = false; qr.Source = null; qrBitmap?.Dispose(); qrBitmap = null; }
                    else
                    {
                        using var generator = new QRCodeGenerator();
                        using var data = generator.CreateQrCode(p.Text, QRCodeGenerator.ECCLevel.M);
                        using var renderer = new PngByteQRCode(data);
                        byte[] png = renderer.GetGraphic(8);
                        try { using var ms = new MemoryStream(png); qrBitmap = new Bitmap(ms); }
                        finally { CryptographicOperations.ZeroMemory(png); }
                        qr.Source = qrBitmap; qr.IsVisible = true;
                    }
                    return Task.CompletedTask;
                });
                Action(T("Копировать код", "Копіювати код", "Copy code"), Icon.Copy, () => Copy(p.Code(DateTimeOffset.UtcNow.ToUnixTimeSeconds())));
                break;
            }
            case ScannerKind.Passkey:
                Row(T("Пользователь", "Користувач", "User"), p.Account);
                Row("Relying Party", p.Rp);
                Row("Credential ID", p.CredentialId);
                Row("User Handle", p.UserHandle);
                Reveal(p.Text, settings.ScannerHideSecrets);
                Action(T("Сохранить Passkey", "Зберегти Passkey", "Save Passkey"), Icon.Save, () => Save("passkey", p.Bytes));
                break;
            case ScannerKind.Url:
                var uri = new Uri(p.Text);
                Row(T("Протокол", "Протокол", "Scheme"), uri.Scheme.ToUpperInvariant());
                Row(T("Домен", "Домен", "Domain"), uri.IdnHost);
                Reveal(p.Text, settings.ScannerHideSecrets);
                Action(T("Копировать", "Копіювати", "Copy"), Icon.Copy, () => Copy(p.Text));
                Action(T("Открыть", "Відкрити", "Open"), Icon.Open, async () =>
                {
                    if (!disposed&&await AppConfirmations.AskAsync(owner, title, T("Открыть адрес во внешнем браузере?", "Відкрити адресу в зовнішньому браузері?", "Open the address in your browser?") + "\n" + uri.IdnHost, T("Открыть", "Відкрити", "Open"))&&!disposed)
                        Process.Start(new ProcessStartInfo(p.Text) { UseShellExecute = true });
                });
                break;
            case ScannerKind.Binary:
                Row(T("Размер", "Розмір", "Size"), p.Bytes.Length + " B");
                Reveal(Convert.ToHexString(p.Bytes), settings.ScannerHideSecrets);
                Action(T("Сохранить", "Зберегти", "Save"), Icon.Save, () => Save("bin", p.Bytes));
                break;
            default:
                Row(T("Размер UTF-8", "Розмір UTF-8", "UTF-8 size"), p.Bytes.Length + " B");
                Reveal(p.Text, settings.ScannerHideSecrets);
                Action(T("Копировать", "Копіювати", "Copy"), Icon.Copy, () => Copy(p.Text));
                Action(T("Сохранить", "Зберегти", "Save"), Icon.Save, () => Save("txt", p.Bytes));
                break;
        }
        stack.Children.Add(feedback);
        return new ResultPanel(root,()=>
        {
            if(disposed)return;disposed=true;
            timer?.Stop();
            foreach (var box in secretBoxes) box.Text = "";
            foreach (var block in secretTexts) block.Text = "";
            foreach(var image in stack.Children.OfType<Image>())image.Source=null;
            qrBitmap?.Dispose();qrBitmap=null;
            root.Children.Clear();actions.Children.Clear();stack.Children.Clear();
            if(!running)p.Dispose();
        });
    }

    private static async Task ClearClipboardLater(uint sequence, int seconds)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            // Do not erase clipboard contents copied by another application later.
            for (int i = 0; i < 5 && ScannerNative.GetClipboardSequenceNumber() == sequence; i++)
            {
                if (ScannerNative.TryClearClipboard(sequence)) break;
                await Task.Delay(200);
            }
        }
        catch { /* no logging of clipboard data */ }
    }
}
