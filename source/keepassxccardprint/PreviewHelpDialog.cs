using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using FluentIcons.Common;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint;

// Explicit, context-specific reference for gestures implemented by the two previews.
internal static class PreviewHelpDialog
{
    private static string T(string ru,string uk,string en)=>ScannerResultDialog.T(ru,uk,en);

    internal static Task ShowAsync(Window owner,bool video)
    {
        string title=video?T("Справка: видео и сканирование","Довідка: відео та сканування","Help: video and scanning"):
            T("Справка: карточки и шаблон","Довідка: картки та шаблон","Help: cards and template");
        var win=new Window
        {
            Title=title,Width=620,Height=475,MinWidth=350,MinHeight=220,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,
            RequestedThemeVariant=owner.ActualThemeVariant,CanResize=true
        };
        PrintWindowIcons.Attach(win);
        AdaptiveViewport.LimitDialog(win);
        var screen=owner.Screens.ScreenFromWindow(owner)??owner.Screens.Primary;
        if(screen is not null)
        {
            var limit=DialogScreenPolicy.ClientLimit(screen.WorkingArea,screen.Scaling,new Size(24,64));
            win.MinWidth=Math.Min(win.MinWidth,limit.Width);win.Width=Math.Min(win.Width,limit.Width);
            win.MinHeight=Math.Min(win.MinHeight,limit.Height);win.Height=Math.Min(win.Height,limit.Height);
        }
        var root=new DockPanel{LastChildFill=true};win.Content=root;
        var close=PrintDialogButtons.Create(T("Закрыть","Закрити","Close"),ActionIconVectors.Create(Icon.Dismiss));
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};actions.Children.Add(close);
        var footer=new Border{Child=actions};footer.Classes.Add("app-footer");DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        close.Click+=(_,_)=>win.Close();
        win.KeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;win.Close();}};
        var body=new StackPanel{Spacing=8,Margin=new Thickness(12)};
        root.Children.Add(new ScrollViewer{Content=body,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto});
        StackPanel? section=null;
        void Section(string name)
        {
            section=new StackPanel{Spacing=7};
            section.Children.Add(new TextBlock{Text=name,FontWeight=FontWeight.SemiBold,TextWrapping=TextWrapping.Wrap});
            var card=new Border{Child=section,Padding=new Thickness(10)};card.Classes.Add("settings-card");body.Children.Add(card);
        }
        void Row(string gesture,string description)
        {
            var row=new Grid{ColumnDefinitions=new ColumnDefinitions("150,*"),ColumnSpacing=12};
            row.Children.Add(new TextBlock{Text=gesture,FontWeight=FontWeight.SemiBold,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Top});
            var detail=new TextBlock{Text=description,TextWrapping=TextWrapping.Wrap};Grid.SetColumn(detail,1);row.Children.Add(detail);
            section!.Children.Add(row);
        }
        if(video)
        {
            Section(T("Область распознавания","Ділянка розпізнавання","Recognition region"));
            Row(T("Ctrl + перетаскивание ЛКМ","Ctrl + перетягування ЛКМ","Ctrl + left-drag"),T("Выделить прямоугольник. QR-коды ищутся только внутри него; синяя рамка показывает активную область.","Виділити прямокутник. QR-коди шукаються лише всередині нього; синя рамка показує активну ділянку.","Select a rectangle. QR recognition is restricted to it; a blue outline marks the active region."));
            Row(T("Ctrl + щелчок ЛКМ","Ctrl + клацання ЛКМ","Ctrl + left-click"),T("Снять ограничение и снова искать по всему кадру. Кнопка с крестиком в круге делает то же самое и активна только при заданной области.","Зняти обмеження та знову шукати по всьому кадру. Кнопка з хрестиком у колі робить те саме й активна лише за наявності ділянки.","Clear the restriction and search the full frame again. The circled X does the same and is enabled only when a region is set."));
            Row(T("Щелчок по QR","Клацання по QR","Click a QR code"),T("Открыть результат распознанного QR-кода в разделе QR-кодов.","Відкрити результат розпізнаного QR-коду в розділі QR-кодів.","Open the recognized QR result in the QR codes workspace."));
            Row("Ctrl + V",T("Распознать содержимое буфера обмена, когда доступен источник «Буфер обмена».","Розпізнати вміст буфера обміну, коли доступне джерело «Буфер обміну».","Recognize clipboard contents when the Clipboard source is available."));
        }
        else
        {
            Section(T("Выбор элементов шаблона","Вибір елементів шаблону","Selecting template elements"));
            Row(T("Ctrl + наведение","Ctrl + наведення","Ctrl + hover"),T("Подсветить элемент карточки и показать его название. Отпускание Ctrl убирает временную подсветку.","Підсвітити елемент картки та показати його назву. Відпускання Ctrl прибирає тимчасове підсвічування.","Highlight a card element and display its name. Release Ctrl to clear the temporary highlight."));
            Row(T("Ctrl + щелчок ЛКМ","Ctrl + клацання ЛКМ","Ctrl + left-click"),T("Зафиксировать выбор элемента, открыть соответствующий раздел редактора шаблона и прокрутить к его настройкам.","Зафіксувати вибір елемента, відкрити відповідний розділ редактора шаблону та прокрутити до його параметрів.","Select the element, open its template editor section and scroll to its settings."));
            Row(T("Повторный Ctrl + щелчок","Повторне Ctrl + клацання","Repeat Ctrl + click"),T("Щёлкнуть по уже выбранному элементу или пустому месту, чтобы снять выделение. Обычный щелчок или Esc также снимает выделение.","Клацнути по вже вибраному елементу або порожньому місцю, щоб зняти виділення. Звичайне клацання або Esc також знімає виділення.","Click the selected element again or an empty area to clear selection. A plain click or Esc also clears it."));
            Row(T("Ctrl + движение мыши","Ctrl + рух миші","Ctrl + mouse movement"),T("Просматривать элементы без фиксации выбора. Перетаскивание с Ctrl не фиксирует элемент.","Переглядати елементи без фіксації вибору. Перетягування з Ctrl не фіксує елемент.","Inspect elements without committing a selection. Ctrl-drag does not select an element."));
        }
        Section(T("Масштаб и перемещение","Масштаб і переміщення","Zoom and pan"));
        Row(T("Колесо мыши","Колесо миші","Mouse wheel"),T("Изменять масштаб относительно указателя мыши, без Ctrl.","Змінювати масштаб відносно вказівника миші, без Ctrl.","Zoom around the mouse pointer, without Ctrl."));
        Row(T("Перетаскивание ЛКМ","Перетягування ЛКМ","Left-drag"),T("Перемещать изображение без Ctrl.","Переміщувати зображення без Ctrl.","Pan the image without Ctrl."));
        Row(video?T("Кнопки «Вписать» / 1:1","Кнопки «Вмістити» / 1:1","Fit / 1:1 buttons"):"Ctrl + 0 / Ctrl + 1",
            video?T("Вписать кадр целиком или показать один пиксель кадра на один физический пиксель экрана.","Вмістити весь кадр або показати один піксель кадру на один фізичний піксель екрана.","Fit the full frame or display one source pixel per physical screen pixel."):
                T("Вписать карточку или лист в окно / установить масштаб 100%. Те же операции доступны кнопками панели.","Вмістити картку або аркуш у вікно / встановити масштаб 100%. Ті самі операції доступні кнопками панелі.","Fit the card or sheet to the viewport / set zoom to 100%. The toolbar buttons perform the same operations."));
        return win.ShowDialog(owner);
    }
}

public partial class MainWindow
{
    private async void OnOpenCardPreviewHelp(object? sender,RoutedEventArgs e)=>await PreviewHelpDialog.ShowAsync(this,false);
}
