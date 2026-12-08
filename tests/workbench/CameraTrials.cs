using System.Diagnostics;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using FlashCap;
using FlashCap.Devices;
using KeePassXCCardPrint.Services;
using QRCoder;
using SkiaSharp;

namespace KeePassXCCardPrint.Testing;

// Camera test does not open the normal application, read its settings implicitly,
// save a camera profile or persist a captured frame. Imported profiles are read-only.
internal sealed class CameraTrials : Window
{
    private readonly ComboBox _source=new(), _mode=new(), _fixture=new(), _medium=new();
    private readonly Image _image=new(){HorizontalAlignment=HorizontalAlignment.Left};
    private readonly TextBlock _info=new(){TextWrapping=Avalonia.Media.TextWrapping.Wrap};
    private readonly TextBlock _status=new(){TextWrapping=Avalonia.Media.TextWrapping.Wrap};
    private readonly Button _run=new(){Content="Попытка (до 5 с)"}, _stop=new(){Content="Отмена",IsEnabled=false}, _import=new(){Content="Импорт профилей камер (DPAPI)"}, _refresh=new(){Content="Обновить камеры"};
    private readonly List<NetworkCameraProfile> _profiles=[];
    private readonly Dictionary<string,(int Count,int Success)> _totals=new();
    private readonly Action<string> _record;
    private Bitmap? _display;
    private CancellationTokenSource? _cancel;
    private bool _busy;
    private sealed record Source(CaptureDeviceDescriptor? Local, NetworkCameraProfile? Network, string Label)
    { public override string ToString()=>Label; }
    private sealed record Mode(int Index,string Label) { public override string ToString()=>Label; }
    internal CameraTrials(Action<string> record)
    {
        _record=record; Title="Технологические испытания — камера"; Width=860; Height=800; MinWidth=500; MinHeight=450;
        var root=new StackPanel{Margin=new Thickness(16),Spacing=8};
        root.Children.Add(new TextBlock{Text="Камера: экран или бумага",FontSize=20});
        root.Children.Add(new TextBlock{Text="Только тестовые QR. Выберите камеру и профиль QR. Перед каждой попыткой заново наведите камеру. Сетевые профили можно явно импортировать из scanner-network.dpapi на этом ПК; не изменяются и не попадают в отчёт. Незащищённый транспорт — только для синтетических данных.",TextWrapping=Avalonia.Media.TextWrapping.Wrap});
        root.Children.Add(_refresh); root.Children.Add(_import); root.Children.Add(_source); root.Children.Add(_mode);
        _fixture.ItemsSource=QrFixture.All;_fixture.SelectedIndex=0;root.Children.Add(_fixture);
        _medium.ItemsSource=new[]{"Экран","Бумага"};_medium.SelectedIndex=0;root.Children.Add(_medium);
        root.Children.Add(_info);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6};actions.Children.Add(_run);actions.Children.Add(_stop);root.Children.Add(actions);root.Children.Add(_status);root.Children.Add(_image);
        Content=new ScrollViewer{Content=root};
        _source.SelectionChanged+=(_,_)=>Modes(); _fixture.SelectionChanged+=(_,_)=>ShowQr(); _medium.SelectionChanged+=(_,_)=>ShowQr();
        _refresh.Click+=async(_,_)=>await Discover();
        _import.Click+=async(_,_)=>{
            if(_busy)return;
            try { var files=await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{Title="scanner-network.dpapi (явный импорт)",AllowMultiple=false}); if(files.Count==0)return; var path=files[0].TryGetLocalPath(); if(path is null)return; _profiles.Clear(); _profiles.AddRange(NetworkCameraProfiles.LoadFrom(path).Where(p=>p.Validate(out _))); await Discover(); }
            catch(Exception ex){_status.Text="Импорт не выполнен: "+ex.GetType().Name;}
        };
        _run.Click+=async(_,_)=>await Run();_stop.Click+=(_,_)=>_cancel?.Cancel();
        Opened+=async(_,_)=>await Discover();
        Closing+=(_,e)=>{if(_busy){e.Cancel=true;_cancel?.Cancel();}};
        Closed+=(_,_)=>{_image.Source=null;_display?.Dispose();};ShowQr();
    }
    private async Task Discover()
    {
        if(_busy)return; SetBusy(true);
        try
        {
            var devices=await Task.Run(()=>OperatingSystem.IsWindowsVersionAtLeast(6, 1)?new MediaFoundationDevices().GetDescriptors().Where(d=>d.Characteristics.Length>0).ToArray():Array.Empty<CaptureDeviceDescriptor>());
            _source.ItemsSource=devices.Select(d=>new Source(d,null,d.Name)).Concat(_profiles.Select(p=>new Source(null,p,p.DisplayName(_profiles)+" / "+p.ProtocolLabel))).ToArray();_source.SelectedIndex=0;_status.Text="Выберите источник; готово к попытке.";
        }
        catch(Exception ex){_status.Text="Поиск камер: "+ex.GetType().Name;}
        finally{SetBusy(false);}
    }
    private void Modes()
    {
        _mode.ItemsSource=(_source.SelectedItem as Source)?.Local?.Characteristics.Select((m,i)=>new Mode(i,$"{m.Width} × {m.Height} — {m}")).ToArray()??[]; _mode.SelectedIndex=0;
        _mode.IsEnabled=!_busy&&(_source.SelectedItem as Source)?.Local is not null;
    }
    private void ShowQr()
    {
        if(_fixture.SelectedItem is not QrFixture f)return;
        using var gen=new QRCodeGenerator();using var qr=gen.CreateQrCode(f.Payload(),f.Ecc);using var png=new PngByteQRCode(qr);
        using var stream=new MemoryStream(png.GetGraphic(5));var next=new Bitmap(stream);_image.Source=next;_display?.Dispose();_display=next;
        _image.Width=qr.ModuleMatrix.Count*5;_image.Height=_image.Width;_image.IsVisible=_medium.SelectedIndex!=1;
        _info.Text=$"QR v{(qr.ModuleMatrix.Count-25)/4}-{f.Ecc}; {f.Bytes} bytes; {qr.ModuleMatrix.Count} modules including quiet zone. Бумага: соответствующая страница нового PDF. Размер QR на мониторе зависит от DPI и масштаба Windows.";
    }
    private void SetBusy(bool value)
    {
        _busy=value;_source.IsEnabled=_fixture.IsEnabled=_medium.IsEnabled=_refresh.IsEnabled=_import.IsEnabled=_run.IsEnabled=!value;_mode.IsEnabled=!value&&(_source.SelectedItem as Source)?.Local is not null;_stop.IsEnabled=value&&_cancel is not null;
    }
    private async Task Run()
    {
        if(_busy||_source.SelectedItem is not Source source||_fixture.SelectedItem is not QrFixture fixture)return;
        string medium=_medium.SelectedIndex==1?"paper":"screen";int mode=(_mode.SelectedItem as Mode)?.Index??0;
        using var cancel=new CancellationTokenSource();_cancel=cancel;SetBusy(true);_status.Text="Ожидание камеры и распознавание…";
        try
        {
            var result=await Task.Run(()=>Measure(source,mode,fixture,cancel.Token));
            string group=$"{medium} / {fixture} / {result.Resolution} / source {_source.SelectedIndex+1} / mode {mode+1}";
            var total=_totals.GetValueOrDefault(group);if(result.Frames>0&&!result.Cancelled)total=(total.Count+1,total.Success+(result.Success?1:0));_totals[group]=total;
            string rate=total.Count==0?"n/a":$"{100.0*total.Success/total.Count:F1}%";
            string summary=$"Camera {group}: {result.Text}; trials {total.Success}/{total.Count} ({rate})";
            _status.Text=summary;_record(summary);
        }
        catch(Exception ex){_status.Text="Камера: "+ex.GetType().Name;_record($"Camera {medium} / {fixture}: ERROR {ex.GetType().Name} (not a completed trial)");}
        finally{_cancel=null;SetBusy(false);}
    }
    private sealed record Trial(bool Success,bool Cancelled,int Frames,string Resolution,string Text);
    private static async Task<Trial> Measure(Source source,int mode,QrFixture fixture,CancellationToken external)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(external);stop.CancelAfter(TimeSpan.FromSeconds(15));
        SKBitmap? latest=null;var gate=new object();bool accepting=true;long first=0;int frames=0;string resolution="unknown";double module=0;long ms=0;bool success=false,windowCompleted=false;string state="";int busy=0;
        var expected=fixture.Payload();var watch=Stopwatch.StartNew();
        void Offer(SKBitmap bitmap)
        {
            SKBitmap? obsolete;
            lock(gate)
            {
                if(!accepting)obsolete=bitmap;
                else{if(first==0)first=watch.ElapsedMilliseconds+1;obsolete=latest;latest=bitmap;}
            }
            if(obsolete is not null)ScannerPixels.ClearAndDispose(obsolete);
        }
        CaptureDevice? capture=null;Task? network=null;
        try
        {
            if(source.Local is { } device)
            {
                var modes=device.Characteristics;capture=await device.OpenAsync(modes[Math.Clamp(mode,0,modes.Length-1)],scope=>{
                    if(stop.IsCancellationRequested||Interlocked.Exchange(ref busy,1)!=0)return;
                    byte[]? bytes=null;try{bytes=scope.Buffer.CopyImage();using var data=SKData.CreateCopy(bytes);using var codec=SKCodec.Create(data);if(codec is not null&&codec.Info.Width>0&&codec.Info.Height>0&&(long)codec.Info.Width*codec.Info.Height<=32_000_000){var bitmap=SKBitmap.Decode(codec);if(bitmap is not null)Offer(bitmap);}}catch{}finally{if(bytes is not null)CryptographicOperations.ZeroMemory(bytes);Interlocked.Exchange(ref busy,0);}
                });await capture.StartAsync();
            }
            else if(source.Network is { } profile)
                network=Task.Run(()=>NetworkCameraSource.Run(profile,(bitmap,_)=>Offer(bitmap),(s,_)=>Volatile.Write(ref state,s.ToString()),stop.Token));
            else throw new InvalidOperationException();
            while(!stop.IsCancellationRequested)
            {
                SKBitmap? bitmap;long start;lock(gate){bitmap=latest;latest=null;start=first;}
                if(start!=0&&watch.ElapsedMilliseconds-start>=5000){windowCompleted=true;if(bitmap is not null)ScannerPixels.ClearAndDispose(bitmap);break;}
                if(bitmap is not null)
                {
                    try{resolution=$"{bitmap.Width}x{bitmap.Height}";frames++;var hits=ScannerDecoder.Decode(bitmap,ScannerSensitivity.Adaptive,true,frames,out var d);
                        try{if(hits.Any(h=>h.Payload.Bytes.AsSpan().SequenceEqual(expected))){success=true;module=d.Qr?.ModulePixels??d.ModulePixels;ms=Math.Max(0,watch.ElapsedMilliseconds-start);break;}}finally{foreach(var hit in hits)hit.Dispose();}}finally{ScannerPixels.ClearAndDispose(bitmap);}
                }
                if(network is {IsCompleted:true}&&bitmap is null)break;
                await Task.Delay(80,stop.Token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException)when(stop.IsCancellationRequested){}
        finally
        {
            lock(gate){accepting=false;if(latest is not null)ScannerPixels.ClearAndDispose(latest);latest=null;}stop.Cancel();
            if(capture is not null){try{await capture.StopAsync();}finally{capture.Dispose();}}
            if(network is not null){try{await network;}catch{}}
        }
        bool cancelled=external.IsCancellationRequested||(!success&&!windowCompleted&&frames>0); string outcome=external.IsCancellationRequested?"CANCELLED":frames==0?"NO FRAME":success?"PASS":windowCompleted?"FAIL":"INCOMPLETE";
        return new(success,cancelled,frames,resolution,$"{outcome}; frames analyzed {frames}; first recognition {(success?ms.ToString():"-")} ms from first received frame; module px {(success?module.ToString("F2"):"-")} (estimated); transport state {Volatile.Read(ref state)}");
    }
}
