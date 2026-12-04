using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FluentIcons.Common;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint;

internal static class NetworkCameraDialog
{
    private static string T(string ru,string uk,string en)=>ScannerResultDialog.T(ru,uk,en);
    internal static string StateText(NetworkCameraState state)=>state switch
    {
        NetworkCameraState.Connecting=>T("Подключение…","Підключення…","Connecting…"),
        NetworkCameraState.Receiving=>T("Кадры поступают","Кадри надходять","Receiving frames"),
        NetworkCameraState.Retrying=>T("Переподключение…","Перепідключення…","Reconnecting…"),
        NetworkCameraState.Stopped=>T("Остановлено","Зупинено","Stopped"),
        NetworkCameraState.Authentication=>T("Ошибка авторизации","Помилка авторизації","Authentication failed"),
        NetworkCameraState.Certificate=>T("Не удалось проверить TLS-сертификат","Не вдалося перевірити TLS-сертифікат","TLS certificate verification failed"),
        NetworkCameraState.DecoderMissing=>T("FFmpeg не установлен или не поддерживает выбранный протокол.","FFmpeg не встановлено або він не підтримує обраний протокол.","FFmpeg is missing or does not support the selected protocol."),
        NetworkCameraState.SystemCodecMissing=>T("Системный кодек отсутствует. Выберите другой декодер.","Системний кодек відсутній. Оберіть інший декодер.","System codec missing. Select another decoder."),
        NetworkCameraState.VideoInitializationFailed=>T("Ошибка инициализации декодера","Помилка ініціалізації декодера","Decoder initialization failed"),
        NetworkCameraState.VideoDecodeFailed=>T("Ошибка декодирования видео","Помилка декодування відео","Video decoding failed"),
        NetworkCameraState.Unsupported=>T("Неподдерживаемый формат или превышен лимит изображения","Непідтримуваний формат або перевищено ліміт зображення","Unsupported format or image limit exceeded"),
        NetworkCameraState.Timeout=>T("Истекло время ожидания кадра","Минув час очікування кадру","Frame timeout"),
        _=>T("Не удалось получить кадр. Проверьте адрес, сеть и формат.","Не вдалося отримати кадр. Перевірте адресу, мережу та формат.","Could not receive a frame. Check address, network and format.")
    };
    internal static async Task<NetworkCameraProfile?> Edit(Window owner,NetworkCameraProfile? initial,IReadOnlyList<NetworkCameraProfile> existing,Func<NetworkCameraProfile,bool> persist)
    {
        var win=new Window{Title=initial is null?T("Добавить сетевую камеру","Додати мережеву камеру","Add network camera"):T("Изменить сетевую камеру","Змінити мережеву камеру","Edit network camera"),RequestedThemeVariant=owner.ActualThemeVariant,Width=680,MinWidth=420,Height=700,MinHeight=260,MaxHeight=800,SizeToContent=SizeToContent.Manual,WindowStartupLocation=WindowStartupLocation.CenterOwner,WindowDecorations=WindowDecorations.Full,ShowInTaskbar=false};
        PrintWindowIcons.Attach(win);
        var stack=new StackPanel{Spacing=8,Margin=new Thickness(12)};
        var form=new StackPanel{Spacing=6};
        var name=new TextBox{MaxLength=80};var address=new TextBox{MaxLength=2048,PlaceholderText="rtsps://192.168.1.10:322/…"};
        var user=new TextBox{MaxLength=128};var password=new TextBox{PasswordChar='●',MaxLength=512};
        var srtPass=new TextBox{PasswordChar='●'};
        var srtLatency=new NumericUpDown{Minimum=20,Maximum=10000,Increment=50,Value=500};
        var srtBox=new StackPanel{Spacing=4,IsVisible=false};
        var srtEngine=new ComboBox{ItemsSource=new[]{"Haivision SRT"},SelectedIndex=0};
        void RefreshSrtEngine(bool keepFfmpeg)
        {
            srtEngine.ItemsSource=NetworkFfmpegManager.IsReady||keepFfmpeg?new[]{"Haivision SRT","FFmpeg"}:new[]{"Haivision SRT"};
            srtEngine.SelectedIndex=keepFfmpeg?1:0;
        }
        var allow=new CheckBox{Content=T("Разрешить незашифрованное HTTP / RTSP","Дозволити незашифроване HTTP / RTSP","Allow unencrypted HTTP / RTSP")};
        var udp=new CheckBox{Content=T("RTSP: RTP через UDP (если TCP не поддерживается)","RTSP: RTP через UDP (якщо TCP не підтримується)","RTSP: RTP over UDP (if TCP is unsupported)")};
        var engine=new ComboBox{ItemsSource=new[]{"SharpRTSP","FFmpeg"},SelectedIndex=0};
        var transport=new ComboBox{ItemsSource=new[]{"HTTP","HTTPS","RTSP","RTSPS","WebRTC","SRT"},SelectedIndex=3};
        bool syncingProtocol=false;
        var signaling=new ComboBox{ItemsSource=new[]{T("WHEP — стандартная сигнализация","WHEP — стандартна сигналізація","WHEP — standard signaling"),"Guardian Eye — JSON ICE"},SelectedIndex=0};
        var signalingBox=new StackPanel{Spacing=4,IsVisible=false};
        var signalingHint=new TextBlock{TextWrapping=TextWrapping.Wrap,FontSize=11};
        string SelectedScheme()=>transport.SelectedIndex switch{0=>"http",1 or 4=>"https",2=>"rtsp",5=>"srt",_=>"rtsps"};
        int ProtocolIndex(string? value)=>Uri.TryCreate(value,UriKind.Absolute,out var parsed)?parsed.Scheme switch{"http"=>0,"https"=>1,"rtsp"=>2,"rtsps"=>3,"srt"=>5,_=>-1}:-1;
        var codec=new ComboBox{ItemsSource=new[]{T("Автоматически","Автоматично","Automatic"),"H.264","H.265"},SelectedIndex=0};
        var codecBox=new StackPanel{Spacing=4};
        string webCaData="";
        var decoder=new ComboBox();var decoderBox=new StackPanel{Spacing=4};
        var decoderFallback=new CheckBox{Content=T("Резервный декодер при отказе","Резервний декодер при відмові","Fallback decoder on failure"),IsChecked=false};
        var decoderChoices=new List<(string Id,string Label)>{("auto",T("Автоматически","Автоматично","Automatic")),("hardware",T("Только аппаратные","Лише апаратні","Hardware only")),("software",T("Только программные","Лише програмні","Software only"))};
        var available=VideoDecoderManager.Available();
        decoderChoices.RemoveAll(c=>c.Id=="hardware"&&!available.Any(d=>d.Hardware)||c.Id=="software"&&!available.Any(d=>!d.Hardware));
        decoderChoices.AddRange(available.Select(c=>(c.Id,c.Label)));
        void SelectDecoder(string id)
        {
            decoder.ItemsSource=decoderChoices.Select(c=>c.Label).ToArray();decoder.SelectedIndex=decoderChoices.FindIndex(c=>c.Id==id);
        }
        SelectDecoder("auto");
        string savedDecoder="auto";
        string DecoderId()=>decoder.SelectedIndex>=0&&decoder.SelectedIndex<decoderChoices.Count?decoderChoices[decoder.SelectedIndex].Id:savedDecoder;
        var engineBox=new StackPanel{Spacing=4};var engineStatus=new TextBlock{TextWrapping=TextWrapping.Wrap,FontSize=11};
        var reconnect=new CheckBox{Content=T("Автоматическое переподключение","Автоматичне перепідключення","Automatic reconnect"),IsChecked=true};
        var pin=new TextBox{MaxLength=160,PlaceholderText=T("Пусто: системное доверие","Порожньо: системна довіра","Empty: system trust")};
        var ca=new TextBox{IsReadOnly=true,PlaceholderText=T("Пусто: системное доверие","Порожньо: системна довіра","Empty: system trust")};
        var fps=new NumericUpDown{Minimum=0,Maximum=30,Increment=1,Value=0};var timeout=new NumericUpDown{Minimum=3,Maximum=60,Increment=1,Value=10};
        var feedback=new TextBlock{TextWrapping=TextWrapping.Wrap};
        var testDetail=new TextBlock{TextWrapping=TextWrapping.Wrap,FontSize=11};var testDetails=new ScannerView.ScannerSection{Header=T("Подробности проверки","Подробиці перевірки","Test details"),Content=testDetail,IsVisible=false};var security=new TextBlock{TextWrapping=TextWrapping.Wrap,FontSize=12};
        var pinHint=new TextBlock{TextWrapping=TextWrapping.Wrap,FontSize=11,Text=T("Сверьте отпечаток с сертификатом на телефоне. Полученный из сети отпечаток сам по себе не доказывает подлинность.","Звірте відбиток із сертифікатом на телефоні. Отриманий з мережі відбиток сам по собі не доводить справжність.","Compare with the certificate on the phone. A fingerprint received from the network alone does not establish identity.")};
        var root=new DockPanel{LastChildFill=true};var footer=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
        var footerBorder=new Border{Child=footer};footerBorder.Classes.Add("app-footer");DockPanel.SetDock(footerBorder,Dock.Bottom);root.Children.Add(footerBorder);
        // Fixed footer; a finite viewport is essential on short/high-DPI screens.
        var scroll=new ScrollViewer{Content=stack,MinHeight=0,HorizontalContentAlignment=HorizontalAlignment.Stretch,
            HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto};
        root.Children.Add(scroll);win.Content=root;
        var screen=owner.Screens.ScreenFromWindow(owner)??owner.Screens.Primary;
        if(screen is not null)
        {
            var limit=DialogScreenPolicy.ClientLimit(screen.WorkingArea,screen.Scaling,new Size(24,64));
            win.MinWidth=Math.Min(win.MinWidth,limit.Width);win.MinHeight=Math.Min(win.MinHeight,limit.Height);
            win.Width=Math.Min(win.Width,limit.Width);win.Height=Math.Min(win.Height,limit.Height);
        }
        Button Button(string text,Icon icon,Panel panel)
        {
            var b=PrintDialogButtons.Create(text,ActionIconVectors.Create(icon));b.Margin=new Thickness(0,0,5,3);panel.Children.Add(b);return b;
        }
        void Field(string label,Control control,Panel parent)
        {var g=new Grid{ColumnDefinitions=new ColumnDefinitions("155,*"),ColumnSpacing=8};g.Children.Add(new TextBlock{Text=label,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center});control.HorizontalAlignment=HorizontalAlignment.Stretch;Grid.SetColumn(control,1);g.Children.Add(control);parent.Children.Add(g);}
        void Section(string title,Icon icon,Panel panel)
        {
            var heading=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6,Margin=new Thickness(0,0,0,3)};
            heading.Children.Add(ActionIconVectors.Create(icon));
            heading.Children.Add(new TextBlock{Text=title,FontWeight=FontWeight.SemiBold,VerticalAlignment=VerticalAlignment.Center});
            panel.Children.Add(heading);
        }
        Border Card(Control child)
        {
            var card=new Border{Child=child};card.Classes.Add("settings-card");return card;
        }
        stack.Children.Add(form);var connection=new StackPanel{Spacing=6};Section(T("Подключение","Підключення","Connection"),Icon.Link,connection);form.Children.Add(Card(connection));
        Field(T("Название","Назва","Name"),name,connection);Field(T("Протокол","Протокол","Protocol"),transport,connection);
        Field(T("Сигнализация WebRTC","Сигналізація WebRTC","WebRTC signaling"),signaling,signalingBox);
        signalingBox.Children.Add(signalingHint);connection.Children.Add(signalingBox);
        Field(T("Адрес потока","Адреса потоку","Stream URL"),address,connection);
        Field(T("Кодек","Кодек","Codec"),codec,codecBox);
        Field(T("Пользователь","Користувач","Username"),user,connection);Field(T("Пароль","Пароль","Password"),password,connection);
        Field(T("Пароль SRT","Пароль SRT","SRT passphrase"),srtPass,srtBox);
        Field(T("Задержка, мс","Затримка, мс","Latency, ms"),srtLatency,srtBox);
        srtBox.Children.Add(new TextBlock{FontSize=11,TextWrapping=TextWrapping.Wrap,Text=T("Камера: Listener. Приложение: Caller. Пароль: 10–80 байт UTF-8 или пусто.","Камера: Listener. Застосунок: Caller. Пароль: 10–80 байтів UTF-8 або порожньо.","Camera: Listener. Application: Caller. Passphrase: 10–80 UTF-8 bytes or empty.")});
        connection.Children.Add(srtBox);
        var securityBox=new StackPanel{Spacing=5};Section(T("Безопасность","Безпека","Security"),Icon.Shield,securityBox);
        securityBox.Children.Add(allow);
        Field(T("Транспорт","Транспорт","Transport"),engine,engineBox);
        Field(T("Транспорт","Транспорт","Transport"),srtEngine,engineBox);
        Field(T("Декодер","Декодер","Decoder"),decoder,decoderBox);decoderBox.Children.Add(decoderFallback);engineBox.Children.Add(decoderBox);
        var decoderHint=new TextBlock{FontSize=11,TextWrapping=TextWrapping.Wrap};decoderBox.Children.Add(decoderHint);
        void DecoderHint()
        {
            bool manual=decoder.SelectedIndex>=0&&DecoderId() is not ("auto" or "hardware" or "software");decoderFallback.IsEnabled=manual;decoderFallback.IsVisible=manual;
            decoderHint.Text=decoder.SelectedIndex<0?T("Сохранённый декодер недоступен. Выберите другой или сохраните прежнее значение без изменений.","Збережений декодер недоступний. Оберіть інший або збережіть попереднє значення без змін.","Saved decoder unavailable. Choose another or keep the saved value unchanged."):manual?T("Выбранный декодер обязателен, если резервирование выключено.","Обраний декодер обов’язковий, якщо резервування вимкнено.","Use the selected decoder only unless fallback is enabled."):
                T("Выбор по результатам теста: скорость и стабильность, без приоритета GPU.","Вибір за результатами тесту: швидкість і стабільність, без пріоритету GPU.","Select by tested speed and stability, without GPU preference.");
        }
        decoder.SelectionChanged+=(_,_)=>{decoderFallback.IsChecked=false;DecoderHint();};DecoderHint();
        decoderFallback.IsEnabled=false;
        var ffmpegActions=new WrapPanel();var manage=Button(T("Управление FFmpeg","Керування FFmpeg","Manage FFmpeg"),Icon.Settings,ffmpegActions);engineBox.Children.Add(engineStatus);engineBox.Children.Add(ffmpegActions);
        var securityRow=new Grid{ColumnDefinitions=new ColumnDefinitions("Auto,*"),ColumnSpacing=6};var securityIcon=new ContentControl{VerticalAlignment=VerticalAlignment.Top};securityRow.Children.Add(securityIcon);Grid.SetColumn(security,1);securityRow.Children.Add(security);securityBox.Children.Add(securityRow);
        var receivedPin=new TextBox{IsReadOnly=true,IsVisible=false};
        var pinBox=new StackPanel{Spacing=4};Field(T("SHA-256 сертификата","SHA-256 сертифіката","Certificate SHA-256"),pin,pinBox);pinBox.Children.Add(pinHint);
        var pinActions=new WrapPanel();var probe=Button(T("Получить отпечаток","Отримати відбиток","Read fingerprint"),Icon.ArrowSync,pinActions);pinBox.Children.Add(pinActions);pinBox.Children.Add(receivedPin);securityBox.Children.Add(pinBox);
        var caBox=new StackPanel{Spacing=4};Field(T("PEM (CA / сертификат)","PEM (CA / сертифікат)","PEM (CA / certificate)"),ca,caBox);
        var caActions=new WrapPanel();var chooseCa=Button(T("Выбрать PEM","Обрати PEM","Choose PEM"),Icon.FolderOpen,caActions);var clearCa=Button(T("Очистить","Очистити","Clear"),Icon.Dismiss,caActions);caBox.Children.Add(caActions);securityBox.Children.Add(caBox);form.Children.Add(Card(securityBox));
        var video=new StackPanel{Spacing=5};Section(T("Видео и подключение","Відео та підключення","Video and connection"),Icon.Video,video);video.Children.Add(engineBox);video.Children.Add(udp);
        Field(T("Кадров/с (0 — авто)","Кадрів/с (0 — авто)","Output FPS (0 = auto)"),fps,video);Field(T("Тайм-аут, с","Тайм-аут, с","Timeout, s"),timeout,video);video.Children.Add(reconnect);
        form.Children.Add(Card(video));
        video.Children.Insert(1,codecBox);
        ToolTip.SetTip(address,T("URL потока или HTTPS-адрес WebRTC. Профиль хранится локально под DPAPI.","URL потоку або HTTPS-адреса WebRTC. Профіль зберігається локально під DPAPI.","Stream URL or WebRTC HTTPS endpoint. Profile is stored locally using DPAPI."));
        stack.Children.Add(feedback);stack.Children.Add(testDetails);
        var test=Button(T("Проверить подключение","Перевірити підключення","Test connection"),Icon.ArrowSync,footer);var save=Button(T("Сохранить","Зберегти","Save"),Icon.Checkmark,footer);var close=Button(T("Отмена","Скасувати","Cancel"),Icon.Dismiss,footer);
        var progress=new ProgressBar{IsIndeterminate=true,Height=3,IsVisible=false};stack.Children.Add(progress);
        bool loading=false,busy=false;string id=Guid.NewGuid().ToString("N");
        string lastAddress="",lastEngine="sharp";
        NetworkCameraProfile? result=null;CancellationTokenSource? cancel=null;
        void Security()
        {
            Uri.TryCreate(address.Text,UriKind.Absolute,out var uri);string scheme=SelectedScheme();
            bool web=transport.SelectedIndex==4;bool rtsp=scheme is "rtsp" or "rtsps";bool srt=scheme=="srt";bool ffmpeg=srt?srtEngine.SelectedIndex==1:rtsp&&engine.SelectedIndex==1;
            srtBox.IsVisible=srt;
            if(user.Parent is Control userRow)userRow.IsVisible=!srt;
            if(password.Parent is Control passwordRow)passwordRow.IsVisible=!srt;
            signalingBox.IsVisible=web;
            signalingHint.Text=signaling.SelectedIndex==1?
                T("WebRTC + расширение Guardian Eye: HTTPS, CSRF и двусторонний JSON ICE.","WebRTC + розширення Guardian Eye: HTTPS, CSRF і двосторонній JSON ICE.","WebRTC + Guardian Eye extension: HTTPS, CSRF and bidirectional JSON ICE."):
                T("WebRTC + WHEP: прямой HTTPS-адрес сеанса, полный SDP с ICE-кандидатами.","WebRTC + WHEP: пряма HTTPS-адреса сеансу, повний SDP з ICE-кандидатами.","WebRTC + WHEP: direct HTTPS session endpoint, complete SDP with ICE candidates.");
            codecBox.IsVisible=web;engineBox.IsVisible=rtsp||web||srt;engine.IsEnabled=!web&&!srt; if(engine.Parent is Control engineRow)engineRow.IsVisible=!web&&!srt;if(srtEngine.Parent is Control srtEngineRow)srtEngineRow.IsVisible=srt;decoderBox.IsVisible=(rtsp||web||srt)&&!ffmpeg;ffmpegActions.IsVisible=ffmpeg;engineStatus.IsVisible=ffmpeg;engineStatus.Text=ffmpeg?FfmpegComponentDialog.Status():"";
            pinBox.IsVisible=web||scheme=="https"||scheme=="rtsps";pin.IsEnabled=scheme!="rtsps"||!ffmpeg||!string.IsNullOrWhiteSpace(pin.Text);caBox.IsVisible=!web&&scheme=="rtsps";probe.IsVisible=web||scheme=="https";probe.IsEnabled=uri?.Scheme=="https";allow.IsVisible=scheme=="rtsps"&&ffmpeg;allow.Content=T("Разрешить непроверенный медиатранспорт FFmpeg (только демо)","Дозволити неперевірений медіатранспорт FFmpeg (лише демо)","Allow unverified FFmpeg transport (demo only)");udp.IsVisible=!web&&scheme=="rtsp";
            address.PlaceholderText=transport.SelectedIndex switch{0=>"http://192.168.1.10:8080/…",1=>"https://192.168.1.10:8443/…",2=>"rtsp://192.168.1.10:554/…",3=>"rtsps://192.168.1.10:322/…",5=>"srt://192.168.1.10:9000",_=>signaling.SelectedIndex==1?"https://192.168.1.10:8443/ge/webrtc/":"https://192.168.1.10:8443/whep"};
            bool plain=(scheme is "http" or "rtsp")||srt&&string.IsNullOrEmpty(srtPass.Text);
            string? srtPasswordError=srt?SrtPasswordError():null;
            bool invalidSrt=srtPasswordError is not null;
            security.ClearValue(TextBlock.ForegroundProperty);
            var marker=ActionIconVectors.Create(plain||invalidSrt||scheme=="rtsps"&&ffmpeg?Icon.Warning:Icon.Link);
            if(plain||invalidSrt||scheme=="rtsps"&&ffmpeg)marker.Foreground=new SolidColorBrush(Color.Parse("#C58A24"));securityIcon.Content=marker;
            security.Text=srtPasswordError??(srt&&!plain?(T("SRT: шифрование обязательно. Защита проверяется при получении кадра.","SRT: шифрування обов’язкове. Захист перевіряється під час отримання кадру.","SRT: encryption required. Protection verified on frame reception.")+(ffmpeg?" "+T("Пароль может быть виден локальным инспекторам процессов.","Пароль може бути видимим локальним інспекторам процесів.","Local process inspectors may see the passphrase."):"")):
                plain?T("Незашифрованное соединение. Кадры и учётные данные могут быть перехвачены. Только демонстрационные карточки.","Незашифроване з’єднання. Кадри й облікові дані можуть бути перехоплені. Лише демонстраційні картки.","Unencrypted connection. Frames and credentials can be intercepted. Demo cards only."):
                scheme=="rtsps"?(ffmpeg?T("FFmpeg запрашивает TLS, но Card Print не подтверждает защиту после возможного перенаправления. Только демонстрационные карточки; пароль виден локальным инспекторам процессов.","FFmpeg запитує TLS, але Card Print не підтверджує захист після можливого переспрямування. Лише демонстраційні картки; пароль видно локальним інспекторам процесів.","FFmpeg requests TLS, but Card Print cannot confirm protection after possible redirects. Demo cards only; local process inspectors may see credentials."):T("TLS, проверка имени и цепочки либо отпечатка, только TCP.","TLS, перевірка імені та ланцюжка або відбитка, лише TCP.","TLS, hostname and chain or pin validation, TCP only.")):
                scheme=="https"? (web?T("WebRTC: HTTPS + DTLS-SRTP.","WebRTC: HTTPS + DTLS-SRTP.","WebRTC: HTTPS + DTLS-SRTP."):T("TLS: системное доверие или подтверждённый отпечаток.","TLS: системна довіра або підтверджений відбиток.","TLS: system trust or verified fingerprint.")):T("Введите полный адрес потока.","Введіть повну адресу потоку.","Enter the full stream URL."));
        }
        string? SrtPasswordError()
        {
            var issue=NetworkCameraProfile.CheckSrtPassphrase(srtPass.Text??"",out int bytes);
            return issue switch
            {
                NetworkCameraProfile.SrtPassphraseIssue.TooShort=>T($"Пароль SRT слишком короткий: {bytes} байт UTF-8. Минимум 10.",$"Пароль SRT закороткий: {bytes} байт UTF-8. Мінімум 10.",$"SRT passphrase is too short: {bytes} UTF-8 bytes. Minimum 10."),
                NetworkCameraProfile.SrtPassphraseIssue.TooLong=>T($"Пароль SRT слишком длинный: {bytes} байт UTF-8. Максимум 80.",$"Пароль SRT задовгий: {bytes} байт UTF-8. Максимум 80.",$"SRT passphrase is too long: {bytes} UTF-8 bytes. Maximum 80."),
                NetworkCameraProfile.SrtPassphraseIssue.InvalidCharacters=>T("Пароль SRT содержит управляющие символы или некорректный Unicode.","Пароль SRT містить керівні символи або некоректний Unicode.","SRT passphrase contains control characters or invalid Unicode."),
                _=>null
            };
        }
        void ClearSrtFeedback()
        {
            if(loading||busy||transport.SelectedIndex!=5)return;
            feedback.Text="";testDetail.Text="";testDetails.IsVisible=false;
        }
        void Fill(NetworkCameraProfile p)
        {
            loading=true;transport.SelectedIndex=p.WebRtc?4:(ProtocolIndex(p.Address)<0?3:ProtocolIndex(p.Address));signaling.SelectedIndex=p.WebRtcSignalingMode=="guardian-eye"?1:0;codec.SelectedIndex=p.WebRtcCodec=="h264"?1:p.WebRtcCodec=="h265"?2:0;lastAddress=p.Address.Trim();lastEngine=p.Engine;savedDecoder=p.Decoder;engine.SelectedIndex=p.Engine=="ffmpeg"&&!p.Srt?1:0;RefreshSrtEngine(p.Srt&&p.Engine=="ffmpeg");SelectDecoder(p.Decoder);decoderFallback.IsChecked=p.DecoderFallback&&(p.Decoder is not ("auto" or "hardware" or "software"));DecoderHint();receivedPin.Text="";receivedPin.IsVisible=false;id=p.Id;name.Text=p.Name;address.Text=p.Address;user.Text=p.User;password.Text=p.Password;srtPass.Text=p.SrtPassphrase;srtLatency.Value=p.SrtLatencyMs;allow.IsChecked=p.AllowPlaintext;udp.IsChecked=p.RtspUdp;pin.Text=p.Pin;ca.Text=p.CaFile;fps.Value=p.Fps;timeout.Value=p.TimeoutSeconds;reconnect.IsChecked=p.Reconnect;webCaData=p.WebRtcCaCertificate;loading=false;Security();ShowCaState();
        }
        NetworkCameraProfile? Read()
        {
            string raw=address.Text?.Trim()??"";Uri.TryCreate(raw,UriKind.Absolute,out var uri);
            if(transport.SelectedIndex==5)
            {
                if(raw.Length>2048||!NetworkCameraProfile.ValidSrtEndpoint(uri))
                {
                    feedback.Text=T("Адрес SRT: укажите srt://адрес:порт (1–65535), без логина, пароля, пути и параметров URL.","Адреса SRT: вкажіть srt://адреса:порт (1–65535), без логіна, пароля, шляху та параметрів URL.","SRT address: enter srt://host:port (1–65535), without credentials, path or URL options.");
                    address.Focus();return null;
                }
                if(SrtPasswordError() is { } error){feedback.Text=error;srtPass.Focus();return null;}
                if(srtLatency.Value is null or <20 or >10000){feedback.Text=T("Задержка SRT: от 20 до 10000 мс.","Затримка SRT: від 20 до 10000 мс.","SRT latency: 20–10000 ms.");srtLatency.Focus();return null;}
                if(fps.Value is null or <0 or >30){feedback.Text=T("Кадров/с: 0 (авто) или 1–30.","Кадрів/с: 0 (авто) або 1–30.","FPS: 0 (auto) or 1–30.");fps.Focus();return null;}
                if(timeout.Value is null or <3 or >60){feedback.Text=T("Тайм-аут: от 3 до 60 секунд.","Тайм-аут: від 3 до 60 секунд.","Timeout: 3–60 seconds.");timeout.Focus();return null;}
            }
            if(uri is null||uri.Scheme!=SelectedScheme()){feedback.Text=T("Адрес не соответствует выбранному протоколу.","Адреса не відповідає обраному протоколу.","The URL does not match the selected protocol.");return null;}
            bool web=transport.SelectedIndex==4;
            bool srt=uri.Scheme=="srt";
            if(web&&signaling.SelectedIndex==1&&!NetworkCameraProfile.IsGuardianEyeViewer(uri))
            {feedback.Text=T("Для Guardian Eye укажите HTTPS-адрес страницы /ge/webrtc/ с завершающим слешем.","Для Guardian Eye вкажіть HTTPS-адресу сторінки /ge/webrtc/ із завершальним слешем.","For Guardian Eye, enter the HTTPS viewer URL /ge/webrtc/ with a trailing slash.");return null;}
            var p=new NetworkCameraProfile{Id=id,Name=name.Text?.Trim()??"",Address=raw,User=srt?"":user.Text??"",Password=srt?"":password.Text??"",SrtPassphrase=srt?srtPass.Text??"":"",SrtLatencyMs=(int)(srtLatency.Value??500),AllowPlaintext=srt?string.IsNullOrEmpty(srtPass.Text):!web&&((uri.Scheme is "http" or "rtsp")||uri.Scheme=="rtsps"&&engine.SelectedIndex==1&&allow.IsChecked==true),WebRtc=web,WebRtcCodec=codec.SelectedIndex==1?"h264":codec.SelectedIndex==2?"h265":"auto",
                Engine=srt?(srtEngine.SelectedIndex==1?"ffmpeg":"srt"):!web&&(uri.Scheme is "rtsp" or "rtsps")&&engine.SelectedIndex==1?"ffmpeg":"sharp",Decoder=DecoderId(),DecoderFallback=decoder.SelectedIndex<0?initial?.DecoderFallback==true:decoderFallback.IsChecked==true,Pin=uri?.Scheme is "https" or "rtsps"?NetworkCameraProfile.NormalizePin(pin.Text??""):"",CaFile=uri?.Scheme=="rtsps"?ca.Text??"":"",Fps=(int)(fps.Value??0),TimeoutSeconds=(int)(timeout.Value??10),Reconnect=reconnect.IsChecked==true,RtspUdp=!web&&uri?.Scheme=="rtsp"&&udp.IsChecked==true};
            p.WebRtcCaCertificate=web?webCaData:"";
            p.WebRtcSignaling=web?(signaling.SelectedIndex==1?"guardian-eye":"whep"):"";
            if(p.Name.Length==0)p.Name=uri?.Host??"Camera";
            if(srt&&p.Name.Length>80){feedback.Text=T("Название камеры: не более 80 символов.","Назва камери: не більше 80 символів.","Camera name: at most 80 characters.");name.Focus();return null;}
            if(srt&&!p.Validate(out _)){feedback.Text=T("Недопустимые настройки профиля SRT. Проверьте транспорт и декодер.","Неприпустимі налаштування профілю SRT. Перевірте транспорт і декодер.","Invalid SRT profile settings. Check the transport and decoder.");return null;}
            if(!p.Validate(out _)){feedback.Text=T("Проверьте адрес (без логина/пароля в URL), параметры TLS и разрешение небезопасного транспорта. FFmpeg RTSPS не поддерживает точный отпечаток; не удаляйте его ради подключения секретных карточек.","Перевірте адресу (без логіна/пароля в URL), параметри TLS і дозвіл небезпечного транспорту. FFmpeg RTSPS не підтримує точний відбиток; не видаляйте його заради секретних карток.","Check the URL (no embedded credentials), TLS settings and insecure transport permission. FFmpeg RTSPS does not support exact pins; do not remove a pin to scan secrets.");return null;}
            return p;
        }
        void Busy(bool value)
        {
            busy=value;form.IsEnabled=test.IsEnabled=save.IsEnabled=!value;progress.IsVisible=value;
            if(value){cancel=new CancellationTokenSource();testDetails.IsVisible=false;testDetail.Text="";}else{cancel?.Dispose();cancel=null;}
            var content=new StackPanel{Orientation=Orientation.Horizontal,Spacing=5};content.Children.Add(ActionIconVectors.Create(Icon.Dismiss));content.Children.Add(new TextBlock{Text=value?T("Отменить проверку","Скасувати перевірку","Cancel test"):T("Отмена","Скасувати","Cancel")});close.Content=content;
        }
        signaling.SelectionChanged+=(_,_)=>Security();
        srtPass.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty){ClearSrtFeedback();Security();}};
        address.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty)ClearSrtFeedback();};
        name.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty)ClearSrtFeedback();};
        foreach(var numeric in new[]{srtLatency,fps,timeout})
            numeric.PropertyChanged+=(_,e)=>{if(e.Property==NumericUpDown.ValueProperty)ClearSrtFeedback();};
        srtEngine.SelectionChanged+=(_,_)=>{ClearSrtFeedback();Security();};
        transport.SelectionChanged+=(_,_)=>
        {
            if(loading||syncingProtocol){Security();return;}
            syncingProtocol=true;
            try
            {
                allow.IsChecked=false;udp.IsChecked=false;pin.Text="";ca.Text="";webCaData="";receivedPin.Text="";receivedPin.IsVisible=false;
                if(transport.SelectedIndex is not (2 or 3))engine.SelectedIndex=0;
                // Preserve the host, explicit port and path; never silently guess a new endpoint.
                string current=address.Text?.Trim()??"";
                if(Uri.TryCreate(current,UriKind.Absolute,out var oldUri)&&ProtocolIndex(current)>=0&&oldUri.Scheme!=SelectedScheme())
                    address.Text=SelectedScheme()+current[current.IndexOf(':')..];
            }
            finally{syncingProtocol=false;}
            Security();
        };
        engine.SelectionChanged+=(_,_)=>
        {
            string next=engine.SelectedIndex==1?"ffmpeg":"sharp";
            if(!loading&&next!=lastEngine&&NetworkCameraProfile.ConsentScopeChanged(lastAddress,lastEngine,lastAddress,next))allow.IsChecked=false;
            lastEngine=next;Security();
        };
        manage.Click+=async (_,_)=>{bool keep=srtEngine.SelectedIndex==1;await FfmpegComponentDialog.Show(win);RefreshSrtEngine(keep);Security();};
        address.PropertyChanged+=(_,e)=>
        {
            if(e.Property!=TextBox.TextProperty)return;
            string next=address.Text?.Trim()??"";
            if(!loading&&next!=lastAddress)
            {
                if(NetworkCameraProfile.ConsentScopeChanged(lastAddress,lastEngine,next,lastEngine))allow.IsChecked=false;
                udp.IsChecked=false;pin.Text="";ca.Text="";receivedPin.Text="";receivedPin.IsVisible=false;
            }
            lastAddress=next;
            if(!loading&&!syncingProtocol)
            {
                int inferred=ProtocolIndex(next);
                if(inferred>=0&&!(transport.SelectedIndex==4&&inferred==1)&&inferred!=transport.SelectedIndex)
                {
                    syncingProtocol=true;
                    try{transport.SelectedIndex=inferred;if(inferred is not (2 or 3))engine.SelectedIndex=0;}
                    finally{syncingProtocol=false;}
                }
            }
            Security();
        };
        chooseCa.Click+=async (_,_)=>
        {
            var files=await win.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{AllowMultiple=false,FileTypeFilter=[new FilePickerFileType("PEM / CRT"){Patterns=["*.pem","*.crt","*.cer"]}]});
            if(files.Count>0)ca.Text=files[0].TryGetLocalPath()??"";
        };
        clearCa.Click+=(_,_)=>ca.Text="";
        // The normal connection flow asks for trust only when it is needed.
        // Keep all manual certificate tools together in one collapsed section.
        var certificateTools=new StackPanel{Spacing=4};
        foreach(var child in pinBox.Children.ToArray())
        {pinBox.Children.Remove(child);certificateTools.Children.Add(child);}
        var certificateDetails=new ScannerView.ScannerSection{Header=T("Дополнительно: сертификат","Додатково: сертифікат","Advanced: certificate"),Content=certificateTools,IsExpanded=false,HorizontalAlignment=HorizontalAlignment.Stretch};
        pinBox.Children.Add(certificateDetails);
        var pinResult=new TextBlock{TextWrapping=TextWrapping.Wrap,IsVisible=false};
        pinBox.Children.Add(pinResult);
        var trustActions=new WrapPanel();certificateTools.Children.Add(trustActions);
        var trustPeer=Button(T("Доверять полученному сертификату…","Довіряти отриманому сертифікату…","Trust received certificate…"),Icon.Checkmark,trustActions);
        trustActions.IsVisible=false;
        var caImportActions=new WrapPanel();certificateTools.Children.Add(caImportActions);
        var importWebCa=Button(T("Выбрать сертификат…","Обрати сертифікат…","Choose certificate…"),Icon.FolderOpen,caImportActions);
        var removeWebCa=Button(T("Удалить сертификат","Видалити сертифікат","Remove certificate"),Icon.Dismiss,caImportActions);
        var caImportStatus=new TextBlock{TextWrapping=TextWrapping.Wrap,IsVisible=false};certificateTools.Children.Add(caImportStatus);
        void ShowCaState()
        {
            bool web=transport.SelectedIndex==4;
            bool has=web&&webCaData.Length>0;
            bool canImport=web&&!has&&NetworkCameraProfile.NormalizePin(pin.Text??"") is {Length:64} expected&&expected.All(Uri.IsHexDigit);
            caImportActions.IsVisible=has||canImport;importWebCa.IsVisible=canImport;removeWebCa.IsVisible=has;
            caImportStatus.IsVisible=has||canImport;
            caImportStatus.Text=has?T("Сертификат CA сохранён в профиле; Windows не изменяется.","Сертифікат CA збережено в профілі; Windows не змінюється.","CA certificate stored in profile; Windows is unchanged."):
                T("Если камера выдала отпечаток CA, экспортируйте её сертификат CER/PEM и выберите файл один раз.","Якщо камера видала відбиток CA, експортуйте її сертифікат CER/PEM та оберіть файл один раз.","If the camera supplied a CA fingerprint, export its CER/PEM certificate and choose the file once.");
        }
        removeWebCa.Click+=(_,_)=>{if(busy)return;webCaData="";ShowCaState();ShowPinResult(T("Сертификат удалён из редактируемого профиля.","Сертифікат видалено з редагованого профілю.","Certificate removed from the edited profile."));};
        importWebCa.Click+=async (_,_)=>
        {
            if(busy||transport.SelectedIndex!=4)return;
            string expected=NetworkCameraProfile.NormalizePin(pin.Text??""),endpoint=address.Text?.Trim()??"";
            if(expected.Length!=64||!expected.All(Uri.IsHexDigit))return;
            try
            {
                var files=await win.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{AllowMultiple=false,FileTypeFilter=[new FilePickerFileType("CER / PEM / CRT"){Patterns=["*.cer","*.pem","*.crt","*.der"]}]});
                if(files.Count==0||busy||transport.SelectedIndex!=4||endpoint!=(address.Text?.Trim()??"")||expected!=NetworkCameraProfile.NormalizePin(pin.Text??""))return;
                using var input=await files[0].OpenReadAsync();
                var buffer=new byte[WebRtcNetworkCameraSource.MaxCaFileBytes+1];int count=0;
                while(count<buffer.Length){int read=await input.ReadAsync(buffer.AsMemory(count));if(read==0)break;count+=read;}
                if(busy||transport.SelectedIndex!=4||endpoint!=(address.Text?.Trim()??"")||expected!=NetworkCameraProfile.NormalizePin(pin.Text??""))return;
                webCaData=WebRtcNetworkCameraSource.ImportCa(buffer[..count],expected);
                ShowCaState();ShowPinResult(T("SHA-256 CA совпадает. Нажмите «Проверить подключение».","SHA-256 CA збігається. Натисніть «Перевірити підключення».","CA SHA-256 matches. Click Test connection."));feedback.Text="";
            }
            catch(Exception ex){ShowPinResult(T("Не удалось импортировать CA. Проверьте файл, SHA-256 и срок действия.","Не вдалося імпортувати CA. Перевірте файл, SHA-256 і строк дії.","CA import failed. Check the file, SHA-256 and validity period.")+" "+NetworkCameraSource.SafeFailure(ex));}
        };
        transport.SelectionChanged+=(_,_)=>{if(!loading)ShowCaState();};
        string? observedEndpoint=null;
        void ClearObserved(){observedEndpoint=null;trustActions.IsVisible=false;receivedPin.Text="";receivedPin.IsVisible=false;}
        async Task<bool> ConfirmPeer(string candidate,string previous,Uri endpoint)
        {
            if(candidate.Length!=64||!candidate.All(Uri.IsHexDigit))return false;
            bool changed=previous.Length>0&&!string.Equals(previous,candidate,StringComparison.OrdinalIgnoreCase);
            var confirm=new Window{Title=changed?T("Сертификат отличается","Сертифікат відрізняється","Certificate differs"):T("Доверять камере?","Довіряти камері?","Trust camera?"),RequestedThemeVariant=win.ActualThemeVariant,Width=520,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false};
            PrintWindowIcons.Attach(confirm);
            var body=new StackPanel{Margin=new Thickness(12),Spacing=10};confirm.Content=body;
            body.Children.Add(new TextBlock{Text=endpoint.GetLeftPart(UriPartial.Authority),TextWrapping=TextWrapping.Wrap,FontWeight=FontWeight.SemiBold});
            body.Children.Add(new TextBlock{TextWrapping=TextWrapping.Wrap,Text=changed?T(
                "Полученный сертификат отличается от заданного. Это может быть другой сертификат камеры или подмена. Заменить сохранённый отпечаток только после явного подтверждения?",
                "Отриманий сертифікат відрізняється від заданого. Це може бути інший сертифікат камери або підміна. Замінити збережений відбиток лише після явного підтвердження?",
                "The received certificate differs from the configured one. It may be another camera certificate or an impersonation. Replace the pin only with explicit confirmation?"):T(
                "Камера использует недоверенный сертификат. Запомнить его для следующих подключений?",
                "Камера використовує недовірений сертифікат. Запам’ятати його для наступних підключень?",
                "The camera uses an untrusted certificate. Remember it for future connections?")});
            body.Children.Add(new TextBlock{TextWrapping=TextWrapping.Wrap,Text=T(
                "При первом доверии без независимой сверки подлинность не гарантирована. Используйте тестовые QR-коды и доверенную сеть. При смене сертификата подключение будет заблокировано.",
                "За першої довіри без незалежної звірки справжність не гарантована. Використовуйте тестові QR-коди та довірену мережу. Зміна сертифіката заблокує підключення.",
                "Without independent verification, first-use trust cannot guarantee identity. Use test QR codes and a trusted network. Certificate changes block future connections.")});
            if(changed)body.Children.Add(new TextBox{Text=previous,IsReadOnly=true,TextWrapping=TextWrapping.Wrap});
            body.Children.Add(new TextBox{Text=candidate,IsReadOnly=true,TextWrapping=TextWrapping.Wrap});
            var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};body.Children.Add(actions);bool accepted=false;
            Button(T("Доверять","Довіряти","Trust"),Icon.Checkmark,actions).Click+=(_,_)=>{accepted=true;confirm.Close();};
            Button(T("Отмена","Скасувати","Cancel"),Icon.Dismiss,actions).Click+=(_,_)=>confirm.Close();
            await confirm.ShowDialog(win);
            return accepted;
        }
        trustPeer.Click+=async (_,_)=>
        {
            string candidate=NetworkCameraProfile.NormalizePin(receivedPin.Text??"");
            string endpoint=address.Text?.Trim()??"";
            if(busy||observedEndpoint!=endpoint||!Uri.TryCreate(endpoint,UriKind.Absolute,out var uri)||uri.Scheme!="https")return;
            if(!await ConfirmPeer(candidate,NetworkCameraProfile.NormalizePin(pin.Text??""),uri)||busy||observedEndpoint!=endpoint||(address.Text?.Trim()??"")!=endpoint)return;
            pin.Text=candidate;ClearObserved();
            ShowPinResult(T("Сертификат выбран. Нажмите «Проверить подключение».","Сертифікат вибрано. Натисніть «Перевірити підключення».","Certificate selected. Click Test connection."));
        };
        void ShowPinResult(string text){pinResult.Text=text;pinResult.IsVisible=text.Length>0;}
        address.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty){ShowPinResult("");ClearObserved();if(!loading){webCaData="";ShowCaState();}}};
        pin.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty){ShowPinResult("");if(!loading){webCaData="";ShowCaState();}}};
        transport.SelectionChanged+=(_,_)=>{if(!loading){ClearObserved();ShowPinResult("");feedback.Text="";testDetails.IsVisible=false;testDetail.Text="";}};
        probe.Click+=async (_,_)=>
        {
            if(busy||!Uri.TryCreate(address.Text,UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.UserInfo.Length!=0)return;
            ClearObserved();Busy(true);
            feedback.Text="";
            ShowPinResult(T("Получение HTTPS-сертификата…","Отримання HTTPS-сертифіката…","Reading HTTPS certificate…"));
            try
            {
                var read=await NetworkCameraSource.ReadPeerPin(uri,(int)(timeout.Value??10),cancel!.Token);
                if(!cancel!.IsCancellationRequested)
                {
                    string expected=NetworkCameraProfile.NormalizePin(pin.Text??"");
                    receivedPin.Text=read;receivedPin.IsVisible=true;observedEndpoint=address.Text?.Trim()??"";
                    bool mismatch=!string.Equals(expected,read,StringComparison.OrdinalIgnoreCase);
                    trustActions.IsVisible=mismatch;
                    string result=expected.Length==0?T("Отпечаток получен, но не проверен.","Відбиток отримано, але не перевірено.","Fingerprint received, not verified."):
                        string.Equals(expected,read,StringComparison.OrdinalIgnoreCase)?T("Отпечатки совпадают.","Відбитки збігаються.","Fingerprints match."):
                        T("Введённый SHA-256 отличается от серверного (возможно, это отпечаток CA).","Введений SHA-256 відрізняється від серверного (можливо, це відбиток CA).","The entered SHA-256 differs from the server leaf (it may be a CA fingerprint).");
                    ShowPinResult(result+"\n"+T("Ожидаемый SHA-256: ","Очікуваний SHA-256: ","Expected SHA-256: ")+(expected.Length==0?"—":expected)+"\n"+
                        T("Полученный SHA-256: ","Отриманий SHA-256: ","Received SHA-256: ")+read+"\n"+
                        T("Сверьте с сертификатом на телефоне. Сохранённый отпечаток не изменён.","Звірте із сертифікатом на телефоні. Збережений відбиток не змінено.","Compare with the phone certificate. Saved fingerprint is unchanged."));
                    feedback.Text=result;
                }
            }
            catch(NetworkCameraException ex){if(!cancel!.IsCancellationRequested){feedback.Text=StateText(ex.State);ShowPinResult(feedback.Text+"\n"+ex.Detail);testDetail.Text=ex.Detail;testDetails.IsVisible=ex.Detail.Length>0;}}
            catch(Exception ex){if(!cancel!.IsCancellationRequested){feedback.Text=StateText(NetworkCameraState.Error);ShowPinResult(feedback.Text+"\n"+NetworkCameraSource.SafeFailure(ex));}}
            finally{if(cancel?.IsCancellationRequested==true){feedback.Text=T("Проверка отменена","Перевірку скасовано","Test cancelled");ShowPinResult(feedback.Text);}Busy(false);}
        };
        test.Click+=async (_,_)=>
        {
            if(busy||Read() is not { } p)return;
            if(p.UsesFfmpeg&&!NetworkFfmpegManager.IsReady){await FfmpegComponentDialog.Show(win);Security();if(!NetworkFfmpegManager.IsReady)return;}
            ShowPinResult("");ClearObserved();Busy(true);feedback.Text=StateText(NetworkCameraState.Connecting);
            try
            {
                NetworkCameraSample? sample=null;
                var token=cancel!.Token;
                bool retried=false;
                while(true)
                {
                    try
                    {
                        await Task.Run(()=>NetworkCameraSource.Run(p,(pixels,s)=>{sample=s;ScannerPixels.ClearAndDispose(pixels);},(_,_)=>{},token,true));
                        break;
                    }
                    catch(NetworkCameraException ex) when(p.WebRtc&&!retried&&!token.IsCancellationRequested&&
                        ex.State==NetworkCameraState.Certificate&&ex.RejectedHttpsLeafPin is {Length:64})
                    {
                        string candidate=ex.RejectedHttpsLeafPin!;
                        if(!Uri.TryCreate(p.Address,UriKind.Absolute,out var endpoint)||endpoint.Scheme!="https"||
                            !await ConfirmPeer(candidate,p.Pin,endpoint)||token.IsCancellationRequested)throw;
                        // Trust only the exact certificate shown in the confirmation. Retry once;
                        // a different leaf during the retry still fails certificate validation.
                        p.Pin=candidate;p.WebRtcCaCertificate="";webCaData="";pin.Text=candidate;
                        ClearObserved();ShowCaState();retried=true;
                        feedback.Text=T("Сертификат принят. Подключение…","Сертифікат прийнято. Підключення…","Certificate accepted. Connecting…");
                        ShowPinResult(T("Отпечаток закреплён в редактируемом профиле.","Відбиток закріплено в редагованому профілі.","Fingerprint pinned in the edited profile."));
                    }
                }
                if(!token.IsCancellationRequested&&sample is { } s)feedback.Text=T("Кадр успешно получен: ","Кадр успішно отримано: ","Frame received: ")+$"{s.Width}×{s.Height} · {s.Format} · {s.Bytes:N0} B · {s.ReceiveMs:F0} ms · "+(s.Tls?T("Защита проверена","Захист перевірено","Protection verified"):p.Srt?T("Без шифрования","Без шифрування","Unencrypted"):T("Защита не подтверждена","Захист не підтверджено","Protection not verified"));
            }
            catch(NetworkCameraException ex){if(!cancel!.IsCancellationRequested){feedback.Text=StateText(ex.State);testDetail.Text=ex.Detail;testDetails.IsVisible=ex.Detail.Length>0;
                if(ex.State==NetworkCameraState.Certificate&&ex.Detail.Length>0&&pinBox.IsVisible)ShowPinResult(feedback.Text+"\n"+ex.Detail);}}
            catch{if(!cancel!.IsCancellationRequested)feedback.Text=StateText(NetworkCameraState.Error);}finally{if(cancel?.IsCancellationRequested==true)feedback.Text=T("Проверка отменена","Перевірку скасовано","Test cancelled");Busy(false);}
        };
        save.Click+=(_,_)=>
        {
            if(busy||Read() is not { } p)return;
            if(!persist(p)){feedback.Text=T("Не удалось сохранить профиль. Изменения остались в редакторе.","Не вдалося зберегти профіль. Зміни залишились у редакторі.","Could not save profile. Your edits remain in the editor.");return;}
            result=p;win.Close();
        };
        close.Click+=(_,_)=>{if(busy){cancel?.Cancel();feedback.Text=T("Остановка проверки…","Зупинка перевірки…","Stopping test…");}else win.Close();};
        win.Closing+=(_,e)=>{if(busy){cancel?.Cancel();e.Cancel=true;feedback.Text=T("Остановка проверки…","Зупинка перевірки…","Stopping test…");}};
        Fill(initial??new());
        var inventoryPanel=new WrapPanel();var inspect=Button(T("Диагностика декодеров…","Діагностика декодерів…","Decoder diagnostics…"),Icon.Pulse,inventoryPanel);stack.Children.Add(inventoryPanel);
        inspect.Click+=async (_,_)=>{if(!busy)await VideoDecoderDialog.Show(win);};
        await win.ShowDialog(owner);password.Text="";srtPass.Text="";return result;
    }
}
