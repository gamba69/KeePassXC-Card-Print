using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint;

public sealed partial class ScannerView
{
    private readonly ScannerProtocolPanel _protocol=new();
    private bool _protocolReady;
    private ScannerInputKind? _protocolInput;
    private ScannerWorkspaceState? _protocolWorkspace;
    private NetworkCameraState? _protocolNetwork;
    private int _protocolRetries=-1,_protocolGeneration=-1;
    private bool _protocolSourceError;
    private string _protocolTransport="",_protocolFormat="",_protocolDecoder="";
    private long _rateStarted,_protocolDecoderSampleAt;
    private double _rateReference;
    private readonly ScannerProtocolGate _rateGate=new(),_delayGate=new(),_lightGate=new(),_contrastGate=new(),_invalidGate=new();

    private void ResetProtocolHealth()
    {
        _rateStarted=0;_rateReference=0;_protocolDecoderSampleAt=0;
        _rateGate.Reset();_delayGate.Reset();_lightGate.Reset();_contrastGate.Reset();_invalidGate.Reset();
    }
    private void ResetProtocolSource()
    {
        _protocolReady=false;_protocolInput=null;_protocolWorkspace=null;_protocolNetwork=null;
        _protocolRetries=-1;_protocolGeneration=-1;_protocolSourceError=false;
        _protocolTransport=_protocolFormat=_protocolDecoder="";ResetProtocolHealth();
    }
    private void CameraEvent(ProtocolLevel level,string ru,string uk,string en)=>_protocol.Add(0,level,ru,uk,en);
    private void ObserveProtocolSource()
    {
        if(!_protocolReady)return;
        if(_protocolInput!=_inputKind)
        {
            _protocolInput=_inputKind;
            switch(_inputKind)
            {
                case ScannerInputKind.Camera: CameraEvent(ProtocolLevel.Info,"Источник: камера","Джерело: камера","Source: camera");break;
                case ScannerInputKind.File: CameraEvent(ProtocolLevel.Info,"Источник: файл","Джерело: файл","Source: file");break;
                case ScannerInputKind.Clipboard: CameraEvent(ProtocolLevel.Info,"Источник: буфер обмена","Джерело: буфер обміну","Source: clipboard");break;
            }
        }
        if(_protocolGeneration!=_generation)
        {
            _protocolGeneration=_generation;_protocolNetwork=null;_protocolRetries=-1;
            _protocolFormat=_protocolDecoder="";ResetProtocolHealth();
        }
        var workspace=Workspace;
        if(_protocolWorkspace!=workspace)
        {
            var previous=_protocolWorkspace;_protocolWorkspace=workspace;
            if(previous==ScannerWorkspaceState.Frozen||workspace==ScannerWorkspaceState.Frozen)ResetProtocolHealth();
            switch(workspace)
            {
                case ScannerWorkspaceState.Idle:
                    if(previous is not null and not ScannerWorkspaceState.Idle)
                        CameraEvent(ProtocolLevel.Info,"Источник остановлен / очищен","Джерело зупинено / очищено","Source stopped / cleared");
                    ResetProtocolHealth();break;
                case ScannerWorkspaceState.LocalLive:
                    CameraEvent(ProtocolLevel.Info,previous==ScannerWorkspaceState.Frozen?"Камера продолжена":"Запуск локальной камеры",
                        previous==ScannerWorkspaceState.Frozen?"Роботу камери продовжено":"Запуск локальної камери",
                        previous==ScannerWorkspaceState.Frozen?"Camera resumed":"Starting local camera");break;
                case ScannerWorkspaceState.Frozen:
                    CameraEvent(ProtocolLevel.Info,"Стоп-кадр","Стоп-кадр","Frame frozen");break;
                case ScannerWorkspaceState.NetworkLive when previous==ScannerWorkspaceState.Frozen:
                    CameraEvent(ProtocolLevel.Info,"Камера продолжена","Роботу камери продовжено","Camera resumed");break;
                case ScannerWorkspaceState.Image:
                    CameraEvent(ProtocolLevel.Info,"Изображение загружено","Зображення завантажено","Image loaded");break;
                case ScannerWorkspaceState.Pdf:
                    CameraEvent(ProtocolLevel.Info,"PDF загружен","PDF завантажено","PDF loaded");break;
                case ScannerWorkspaceState.Text:
                    CameraEvent(ProtocolLevel.Info,"Текст получен из буфера","Текст отримано з буфера","Text imported from clipboard");break;
            }
        }
        if(NetworkLive&&(_protocolNetwork!=_networkState||(_networkState==NetworkCameraState.Retrying&&_protocolRetries!=_networkRetries)))
        {
            _protocolNetwork=_networkState;_protocolRetries=_networkRetries;
            switch(_networkState)
            {
                case NetworkCameraState.Connecting:
                    CameraEvent(ProtocolLevel.Info,"Подключение к сетевой камере","Підключення до мережевої камери","Connecting to network camera");break;
                case NetworkCameraState.Receiving:
                    CameraEvent(ProtocolLevel.Info,"Соединение установлено, поток принимается","З’єднання встановлено, потік приймається","Connected, receiving stream");break;
                case NetworkCameraState.Retrying:
                    CameraEvent(ProtocolLevel.Warn,$"Переподключение: {_networkRetries}",$"Перепідключення: {_networkRetries}",$"Reconnect: {_networkRetries}");ResetProtocolHealth();break;
                case NetworkCameraState.Stopped:
                    CameraEvent(ProtocolLevel.Info,"Сетевой поток остановлен","Мережевий потік зупинено","Network stream stopped");ResetProtocolHealth();break;
                default:
                    // Enum identifiers are technical and cannot contain addresses or credentials.
                    CameraEvent(ProtocolLevel.Error,"Ошибка сетевой камеры: "+_networkState,"Помилка мережевої камери: "+_networkState,"Network camera error: "+_networkState);ResetProtocolHealth();break;
            }
        }
        if(NetworkLive&&_networkState==NetworkCameraState.Receiving&&_networkWidth>0&&_networkHeight>0)
        {
            string codec=CurrentStreamCodec switch {"H264"=>"H.264","H265"=>"HEVC Main","Main10"=>"HEVC Main10","JPEG"=>"JPEG","MJPEG"=>"MJPEG",_=>""};
            string format=(codec.Length>0?codec+" · ":"")+$"{_networkWidth}×{_networkHeight}";
            LogProtocolFormat(format);
            // Log only an allow-listed hardware class, not a backend diagnostic string.
            long now=Environment.TickCount64;
            if(now-_protocolDecoderSampleAt>=1000||_protocolDecoderSampleAt==0)
            {
            _protocolDecoderSampleAt=now;
            var setup=Volatile.Read(ref _liveSetup);var active=setup?.ReadState().Active;
            string decoder=_optimizationVisual switch {1=>"GPU",2=>"CPU",_=>""};
            if(decoder=="GPU"&&active is not null&&setup is not null)
            {
                string label=setup.Label(active);
                foreach(string known in new[]{"D3D11","D3D12","CUDA","DXVA2","QSV","Vulkan"})
                    if(label.Contains(known,StringComparison.OrdinalIgnoreCase)){decoder=known;break;}
            }
            if(decoder.Length>0&&decoder!=_protocolDecoder)
            {
                bool changed=_protocolDecoder.Length>0;
                CameraEvent(ProtocolLevel.Info,changed?"Декодер изменён: "+_protocolDecoder+" → "+decoder:"Декодер: "+decoder,
                    changed?"Декодер змінено: "+_protocolDecoder+" → "+decoder:"Декодер: "+decoder,
                    changed?"Decoder changed: "+_protocolDecoder+" → "+decoder:"Decoder: "+decoder);
                _protocolDecoder=decoder;
            }
            }
        }
        else if(_cameraLive&&!NetworkLive&&_bitmap is { } bitmap)
        {
            var source=_displayPixels?.AnalysisBitmap;
            LogProtocolFormat($"{source?.Width??bitmap.PixelSize.Width}×{source?.Height??bitmap.PixelSize.Height}");
        }
        bool error=_sourceError.Length>0;
        if(error&&!_protocolSourceError)CameraEvent(ProtocolLevel.Error,"Ошибка источника; см. состояние камеры","Помилка джерела; див. стан камери","Source error; see camera status");
        _protocolSourceError=error;
    }
    private void LogProtocolFormat(string format)
    {
        if(_protocolFormat==format)return;
        bool changed=_protocolFormat.Length>0;_protocolFormat=format;
        CameraEvent(ProtocolLevel.Info,(changed?"Формат изменён: ":"Формат потока: ")+format,
            (changed?"Формат змінено: ":"Формат потоку: ")+format,(changed?"Format changed: ":"Stream format: ")+format);
    }
    private void ObserveProtocolTransport(string protocol,bool plain,bool secure)
    {
        if(!_protocolReady||!NetworkLive)return;
        // Only known protocol constants can be written to the log.
        if(protocol is not ("HTTP" or "HTTPS" or "RTSP" or "RTSPS" or "SRT"))return;
        string key=_generation+":"+protocol+":"+(plain?"plain":secure?"secure":"unknown");
        if(_protocolTransport==key)return;_protocolTransport=key;
        if(plain)CameraEvent(ProtocolLevel.Warn,"Незашифрованный транспорт: "+protocol,"Незашифрований транспорт: "+protocol,"Unencrypted transport: "+protocol);
        else if(secure)CameraEvent(ProtocolLevel.Info,"Защищённый транспорт: "+protocol,"Захищений транспорт: "+protocol,"Protected transport: "+protocol);
        else CameraEvent(ProtocolLevel.Warn,"Защита транспорта не подтверждена: "+protocol,"Захист транспорту не підтверджено: "+protocol,"Transport protection unverified: "+protocol);
    }
    private void ObserveProtocolHealth(double receive)
    {
        if(!_protocolReady||!_active||!_cameraLive||_frozen||_bitmap is null||NetworkLive&&_networkState!=NetworkCameraState.Receiving)return;
        long now=Environment.TickCount64;
        if(_rateStarted==0)_rateStarted=now;
        // The first stable five-second receive window is a reference, not a
        // guessed nominal camera FPS. Very low configured rates are valid.
        if(_rateReference==0&&now-_rateStarted>=5000&&double.IsFinite(receive)&&receive>=2)_rateReference=receive;
        bool? rate=_rateReference>0&&double.IsFinite(receive)?receive<_rateReference*.5?true:receive>=_rateReference*.75?false:null:null;
        var (delay,light,contrast)=_dashboard.ProtocolHealth(now);
        void Transition(ScannerProtocolGate gate,bool? bad,string ruBad,string ukBad,string enBad,string ruGood,string ukGood,string enGood)
        {
            if(gate.Observe(now,bad) is not { } adverse)return;
            CameraEvent(adverse?ProtocolLevel.Warn:ProtocolLevel.Info,adverse?ruBad:ruGood,adverse?ukBad:ukGood,adverse?enBad:enGood);
        }
        Transition(_rateGate,rate,"Устойчивое снижение частоты приёма","Стійке зниження частоти приймання","Sustained receive-rate drop","Частота приёма восстановлена","Частоту приймання відновлено","Receive rate recovered");
        Transition(_delayGate,delay is double d?d>=250?true:d<=150?false:null:null,
            "Повышенная задержка видео (≥250 ms)","Підвищена затримка відео (≥250 ms)","Elevated video delay (≥250 ms)","Задержка видео нормализовалась","Затримка відео нормалізувалась","Video delay recovered");
        Transition(_lightGate,light is double l?l<45||l>245?true:l>=65&&l<=225?false:null:null,
            "Устойчиво плохая освещённость кадра","Стійко погана освітленість кадру","Sustained poor frame brightness","Освещённость нормализовалась","Освітленість нормалізувалась","Frame brightness recovered");
        Transition(_contrastGate,contrast is double c?c<35?true:c>=75?false:null:null,
            "Устойчиво низкий контраст кадра","Стійко низький контраст кадру","Sustained low frame contrast","Контраст нормализовался","Контраст нормалізувався","Frame contrast recovered");
    }
    private void ObserveProtocolInvalid(bool live,bool invalid,bool confirmed)
    {
        if(!_active)return;
        bool warn=!live?invalid:_invalidGate.Observe(Environment.TickCount64,invalid?true:confirmed?false:null)==true;
        if(warn)_protocol.Add(1,ProtocolLevel.Warn,"Распознан QR с некорректными данными","Розпізнано QR з некоректними даними","QR recognized with invalid data");
    }
    private void LogQrRecognized(ScannerKind kind,bool known)
    {
        string type=kind switch {ScannerKind.Totp=>"TOTP",ScannerKind.Passkey=>"Passkey",ScannerKind.Url=>"URL",ScannerKind.Binary=>"Binary",ScannerKind.Text=>"Text",ScannerKind.Calibration=>"QR TEST",_=>"QR"};
        _protocol.Add(1,ProtocolLevel.Info,(known?"QR распознан повторно: ":"QR распознан: ")+type,
            (known?"QR розпізнано повторно: ":"QR розпізнано: ")+type,(known?"QR recognized again: ":"QR recognized: ")+type);
    }
    private void LogQrFilter()
    {
        bool all=_settings.ScannerAllCodes;
        _protocol.Add(1,ProtocolLevel.Info,all?"Фильтр: все QR-коды":"Фильтр: прикладные QR-коды",
            all?"Фільтр: усі QR-коди":"Фільтр: прикладні QR-коди",all?"Filter: all QR codes":"Filter: application QR codes");
    }
    private void LogQrListAction(bool removed,int count)=>_protocol.Add(1,ProtocolLevel.Info,
        removed?"Результат удалён":$"Список очищен: {count}",removed?"Результат видалено":$"Список очищено: {count}",removed?"Result removed":$"Results cleared: {count}");
}
