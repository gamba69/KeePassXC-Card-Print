// Native SRT transport only. No demuxing, decoding, shell or file output.
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <srt/srt.h>
#include <cstring>
#include <mutex>
#include <new>

#define API extern "C" __declspec(dllexport)
namespace {
struct Session {
    SRTSOCKET socket = SRT_INVALID_SOCK;
    int poll = -1;
    bool encrypted = false;
    int lastError = 0, lastState = 0, lastReject = 0;
    int receiveBufferTuned = 0, udpBufferTuned = 0;
    long long receivedRetrans = 0;
    ~Session() { if (poll >= 0) srt_epoll_release(poll); if (socket != SRT_INVALID_SOCK) srt_close(socket); }
};
// Open can fail before a Session is returned. Thread-local numeric details
// belong to the synchronous KpcSrtOpen caller, not a global last-error slot.
thread_local int openStage=0,openError=0,openState=0,openReject=0;
void rememberOpen(int stage,Session* s) {
    openStage=stage;openError=srt_getlasterror(nullptr);openState=0;openReject=0;
    if(s && s->socket!=SRT_INVALID_SOCK) {
        openState=static_cast<int>(srt_getsockstate(s->socket));openReject=srt_getrejectreason(s->socket);
    }
}
void remember(Session* s) {
    s->lastError=srt_getlasterror(nullptr);s->lastState=static_cast<int>(srt_getsockstate(s->socket));s->lastReject=srt_getrejectreason(s->socket);
}
// Never forward library logs, addresses or credentials into app diagnostics.
void discardLog(void*, int, const char*, int, const char*, const char*) {}
int startup() {
    static std::once_flag once;
    static int result = -1;
    std::call_once(once, [] { result = srt_startup(); if (result == 0) srt_setloghandler(nullptr, discardLog); });
    return result;
}
template<class T> bool set(SRTSOCKET s, SRT_SOCKOPT opt, T val) { return srt_setsockflag(s,opt,&val,sizeof(val)) == 0; }
// Return codes shared with managed wrapper: -1 transport, -2 security,
// -3 setup, -4 timeout, 0 pending/no data, positive success/bytes.
int failure(SRTSOCKET s) {
    const int reason = srt_getrejectreason(s);
    if (reason == SRT_REJ_BADSECRET || reason == SRT_REJ_UNSECURE) return -2;
    if (reason == SRT_REJ_TIMEOUT || srt_getlasterror(nullptr) == SRT_ETIMEOUT) return -4;
    return -1;
}
int protection(Session* s) {
    int km = -1, length = sizeof(km);
    if (srt_getsockflag(s->socket, SRTO_RCVKMSTATE, &km, &length) != 0 || length != sizeof(km)) return -2;
    return km == (s->encrypted ? SRT_KM_S_SECURED : SRT_KM_S_UNSECURED) ? 1 : -2;
}
}
API unsigned KpcSrtVersion() { return srt_getversion(); }
API int KpcSrtOpen(const unsigned char* ip, int ipLength, unsigned scope, int port,
                   const char* password, int passwordLength, int latency, int timeout, Session** result) {
    openStage=1;openError=openState=openReject=0;
    if (!result) return -3;
    *result = nullptr;
    if (!ip || (ipLength != 4 && ipLength != 16) || port < 1 || port > 65535 ||
        (passwordLength != 0 && (!password || passwordLength < 10 || passwordLength > 80)) ||
        latency < 20 || latency > 10000 || timeout < 3000 || timeout > 60000 || startup() != 0) return -3;
    auto* s = new(std::nothrow) Session;
    if (!s) return -3;
    s->encrypted = passwordLength != 0;
    s->socket = srt_create_socket();
    if (s->socket == SRT_INVALID_SOCK) { rememberOpen(2,s);delete s;return -3; }
    if (!set(s->socket,SRTO_TRANSTYPE,SRTT_LIVE) || !set(s->socket,SRTO_ENFORCEDENCRYPTION,true) ||
        !set(s->socket,SRTO_RCVSYN,false) || !set(s->socket,SRTO_SNDSYN,false) ||
        !set(s->socket,SRTO_LATENCY,latency) || !set(s->socket,SRTO_CONNTIMEO,timeout)) {
        rememberOpen(3,s);delete s;return -3;
    }
    if (s->encrypted && srt_setsockflag(s->socket,SRTO_PASSPHRASE,password,passwordLength) != 0) {
        rememberOpen(4,s);delete s;return -3;
    }
    // Buffer tuning is an optimization, not a security condition. Retain the
    // library/OS defaults if either larger buffer is not supported.
    s->receiveBufferTuned=set(s->socket,SRTO_RCVBUF,16*1024*1024)?1:0;
    s->udpBufferTuned=set(s->socket,SRTO_UDP_RCVBUF,16*1024*1024)?1:0;
    s->poll = srt_epoll_create();
    int events = SRT_EPOLL_OUT | SRT_EPOLL_ERR;
    if (s->poll < 0 || srt_epoll_add_usock(s->poll,s->socket,&events) != 0) { rememberOpen(5,s);delete s;return -3; }
    sockaddr_storage address{};
    int length;
    if (ipLength == 4) {
        auto* a = reinterpret_cast<sockaddr_in*>(&address);
        a->sin_family = AF_INET; a->sin_port = htons(static_cast<unsigned short>(port));
        std::memcpy(&a->sin_addr,ip,4); length = sizeof(*a);
    } else {
        auto* a = reinterpret_cast<sockaddr_in6*>(&address);
        a->sin6_family = AF_INET6; a->sin6_port = htons(static_cast<unsigned short>(port)); a->sin6_scope_id = scope;
        std::memcpy(&a->sin6_addr,ip,16); length = sizeof(*a);
    }
    if (srt_connect(s->socket,reinterpret_cast<sockaddr*>(&address),length) == SRT_ERROR) {
        rememberOpen(6,s);const int error = failure(s->socket); delete s; return error;
    }
    *result = s;
    openStage=0;
    return 1;
}
API void KpcSrtLastOpenFailure(int* stage,int* error,int* state,int* reject) {
    if(!stage||!error||!state||!reject)return;
    *stage=openStage;*error=openError;*state=openState;*reject=openReject;
}
API int KpcSrtConnected(Session* s) {
    if (!s) return -3;
    const auto state = srt_getsockstate(s->socket);
    if (state == SRTS_CONNECTED) {
        if (s->poll >= 0) { srt_epoll_release(s->poll); s->poll = -1; }
        const int result=protection(s);if(result<0)remember(s);return result;
    }
    if (state != SRTS_CONNECTING && state != SRTS_OPENED) { remember(s);return failure(s->socket); }
    SRT_EPOLL_EVENT event{};
    const int n = srt_epoll_uwait(s->poll,&event,1,0);
    if (n > 0 && (event.events & SRT_EPOLL_ERR)) { remember(s);return failure(s->socket); }
    if (n < 0 && srt_getlasterror(nullptr) != SRT_ETIMEOUT) { remember(s);return failure(s->socket); }
    return 0;
}
API int KpcSrtRead(Session* s, char* buffer, int capacity) {
    if (!s || !buffer || capacity < 1500 || capacity > 65536) return -3;
    const int n = srt_recvmsg(s->socket,buffer,capacity);
    if (n == SRT_ERROR) {
        const int error = srt_getlasterror(nullptr);
        if (error == SRT_EASYNCRCV || error == SRT_ETIMEOUT) return 0;
        const int result = failure(s->socket);
        s->lastError=error;s->lastState=static_cast<int>(srt_getsockstate(s->socket));s->lastReject=srt_getrejectreason(s->socket);
        return result;
    }
    // Do not deliver a single byte unless the actual receive KM state agrees.
    if (n > 0 && protection(s) < 0) { remember(s);SecureZeroMemory(buffer,n); return -2; }
    return n;
}
// Fixed numeric ABI: no library structures, addresses, payload or error text cross the boundary.
API int KpcSrtStats(Session* s, double* values, int capacity) {
    if (!s || !values || capacity != 9) return 0;
    SRT_TRACEBSTATS st{};
    if (srt_bstats(s->socket,&st,1) == SRT_ERROR) return 0;
    values[0]=st.msRTT;values[1]=st.msRcvTsbPdDelay;values[2]=st.mbpsRecvRate;
    s->receivedRetrans += st.pktRcvRetrans;
    values[3]=st.pktRcvLossTotal;values[4]=static_cast<double>(s->receivedRetrans);values[5]=st.pktRcvDropTotal;
    values[6]=st.msRcvBuf;values[7]=st.byteRcvBuf;values[8]=st.byteAvailRcvBuf;
    return 1;
}
API void KpcSrtFailureInfo(Session* s, int* error, int* state, int* reject) {
    if (!s || !error || !state || !reject) return;
    *error=s->lastError;*state=s->lastState;*reject=s->lastReject;
}
API int KpcSrtBufferInfo(Session* s,int* values,int capacity) {
    if(!s||!values||capacity!=4)return 0;
    values[0]=s->receiveBufferTuned;values[1]=s->udpBufferTuned;
    int length=sizeof(int);values[2]=-1;values[3]=-1;
    if(srt_getsockflag(s->socket,SRTO_RCVBUF,&values[2],&length)!=0)values[2]=-1;
    length=sizeof(int);if(srt_getsockflag(s->socket,SRTO_UDP_RCVBUF,&values[3],&length)!=0)values[3]=-1;
    return 1;
}
API void KpcSrtClose(Session* s) { delete s; }

#ifdef KPC_SRT_SELFTEST
#include <chrono>
#include <thread>
#include <cstdio>
namespace {
struct TestSocket {
    SRTSOCKET value=SRT_INVALID_SOCK;
    ~TestSocket(){if(value!=SRT_INVALID_SOCK)srt_close(value);}
};
bool loopback(const char* senderPass,const char* receiverPass,bool expected) {
    if(startup()!=0)return false;
    TestSocket listener,peer;
    listener.value=srt_create_socket();
    if(listener.value==SRT_INVALID_SOCK||!set(listener.value,SRTO_TRANSTYPE,SRTT_LIVE)||
        !set(listener.value,SRTO_ENFORCEDENCRYPTION,true)||!set(listener.value,SRTO_RCVSYN,false)||
        !set(listener.value,SRTO_SNDSYN,false)||!set(listener.value,SRTO_LATENCY,20))return false;
    if(*senderPass&&srt_setsockflag(listener.value,SRTO_PASSPHRASE,senderPass,static_cast<int>(std::strlen(senderPass)))!=0)return false;
    sockaddr_in address{};address.sin_family=AF_INET;address.sin_addr.s_addr=htonl(INADDR_LOOPBACK);
    if(srt_bind(listener.value,reinterpret_cast<sockaddr*>(&address),sizeof(address))!=0||srt_listen(listener.value,1)!=0)return false;
    int length=sizeof(address);
    if(srt_getsockname(listener.value,reinterpret_cast<sockaddr*>(&address),&length)!=0)return false;
    unsigned char ip[]={127,0,0,1};Session* raw=nullptr;
    int opened=KpcSrtOpen(ip,4,0,ntohs(address.sin_port),receiverPass,static_cast<int>(std::strlen(receiverPass)),20,3000,&raw);
    if(opened<0)return !expected&&opened==-2;
    struct Guard{Session* value;~Guard(){KpcSrtClose(value);}} guard{raw};
    char packet[188]{};packet[0]=0x47;packet[187]=0x5a;
    char buffer[2048]{};bool sent=false,connected=false;
    const auto end=std::chrono::steady_clock::now()+std::chrono::seconds(5);
    while(std::chrono::steady_clock::now()<end) {
        if(!connected) {
            int state=KpcSrtConnected(raw);
            if(state<0)return !expected;
            if(state>0){connected=true;if(!expected)return false;}
        }
        if(peer.value==SRT_INVALID_SOCK) {
            sockaddr_storage from{};int size=sizeof(from);
            peer.value=srt_accept(listener.value,reinterpret_cast<sockaddr*>(&from),&size);
        }
        if(peer.value!=SRT_INVALID_SOCK&&!sent) {
            if(srt_send(peer.value,packet,sizeof(packet))==sizeof(packet))sent=true;
        }
        if(connected) {
            const int n=KpcSrtRead(raw,buffer,sizeof(buffer));
            if(n<0)return false;
            if(n>0) {
                double values[9]{};
                return expected&&n==sizeof(packet)&&std::memcmp(buffer,packet,sizeof(packet))==0&&
                    KpcSrtStats(raw,values,9)==1&&values[0]>=0&&values[1]>=0&&KpcSrtStats(raw,values,8)==0;
            }
        }
        std::this_thread::sleep_for(std::chrono::milliseconds(5));
    }
    return !expected&&!connected;
}
}
int main() {
    char maxPass[81]{};std::memset(maxPass,'x',80);
    if(!loopback("0123456789","0123456789",true)||!loopback(maxPass,maxPass,true)||
       !loopback("","",true)||!loopback("test-passphrase-a","test-passphrase-a",true)||
       !loopback("test-passphrase-a","test-passphrase-b",false)||
       !loopback("test-passphrase-a","",false)||!loopback("","test-passphrase-a",false)) {
        std::fputs("[FAIL] Native SRT loopback/encryption tests.\n",stderr);return 1;
    }
    std::puts("[PASS] Native SRT plaintext/encrypted loopback and mismatch rejection.");return 0;
}
#endif
