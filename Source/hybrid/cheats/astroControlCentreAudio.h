#pragma once
#include <atomic>
#include <condition_variable>
#include <mutex>
#include <thread>
#include <algorithm>
#include <cstring>
#include <chrono>
#include <string>
#include <cmath>

#if defined(_WIN32)
#include <windows.h>
#include <mmdeviceapi.h>
#include <endpointvolume.h>
#include <audiopolicy.h>
#include <audioclient.h>
#include <functiondiscoverykeys_devpkey.h>
#endif

namespace astro::cheats::centre {
struct AudioSnapshot {
    bool ready=false,master_available=false,game_available=false;
    float master=1.0f,game=1.0f;
    bool master_muted=false,game_muted=false;
    char output[160]="Audio controls unavailable";
    bool mic_available=false,mic_muted=false,mic_meter=false,mic_monitoring=false;
    float mic_volume=1.0f,mic_peak=0.0f;
    int input_count=0,input_index=0;
    char input[160]="Microphone unavailable";
};

// The renderer exchanges small values only. All COM/audio-session discovery and writes run
// on this sleeping worker. Nothing is polled while the sound panel is closed.
class SystemAudio {
    std::mutex mutex;
    std::condition_variable wake;
    AudioSnapshot snapshot;
    std::atomic<int> active {0}; // 0=closed, 1=sound, 2=local microphone monitor.
    std::atomic<float> master_request {-1.0f},game_request {-1.0f};
    std::atomic<int> master_mute_request {-1},game_mute_request {-1};
    std::atomic<float> mic_request {-1.0f};
    std::atomic<int> mic_mute_request {-1},input_request {-1};
    int selected_input=0; // Worker-owned; never overwrites a newly queued UI request.
    std::atomic<unsigned> revision {0};

#if defined(_WIN32)
    template<class T> struct Com {
        T* value=nullptr;
        ~Com(){if(value)value->Release();}
        T** Put(){return &value;}
        T* operator->() const{return value;}
        explicit operator bool()const{return value!=nullptr;}
        void Reset(){if(value)value->Release();value=nullptr;}
    };
    std::wstring preferred_input;
    static std::wstring InputPreferencePath() {
        wchar_t path[32768]{};
        const DWORD length=GetModuleFileNameW(nullptr,path,32768);
        if(length==0 || length>=32768)return {};
        std::wstring result(path,length);const auto slash=result.find_last_of(L"/\\");
        return slash==std::wstring::npos?std::wstring{}:result.substr(0,slash+1)+L"astrohybrid-control-centre-input.txt";
    }
    void LoadInputPreference() {
        const auto path=InputPreferencePath();if(path.empty())return;
        HANDLE file=CreateFileW(path.c_str(),GENERIC_READ,FILE_SHARE_READ,nullptr,OPEN_EXISTING,FILE_ATTRIBUTE_NORMAL,nullptr);
        if(file==INVALID_HANDLE_VALUE)return;
        wchar_t data[1024]{};DWORD bytes=0;
        if(ReadFile(file,data,sizeof(data)-sizeof(wchar_t),&bytes,nullptr) && bytes%sizeof(wchar_t)==0)preferred_input.assign(data,bytes/sizeof(wchar_t));
        CloseHandle(file);
        if(preferred_input==L"default")preferred_input.clear();
    }
    void SaveInputPreference() {
        const auto path=InputPreferencePath();if(path.empty())return;
        const auto temp=path+L".tmp";
        HANDLE file=CreateFileW(temp.c_str(),GENERIC_WRITE,0,nullptr,CREATE_ALWAYS,FILE_ATTRIBUTE_NORMAL,nullptr);
        if(file==INVALID_HANDLE_VALUE)return;
        const std::wstring value=preferred_input.empty()?L"default":preferred_input;DWORD bytes=0;
        const bool written=WriteFile(file,value.data(),static_cast<DWORD>(value.size()*sizeof(wchar_t)),&bytes,nullptr)!=FALSE && bytes==value.size()*sizeof(wchar_t);
        CloseHandle(file);
        if(written)MoveFileExW(temp.c_str(),path.c_str(),MOVEFILE_REPLACE_EXISTING);
        else DeleteFileW(temp.c_str());
    }
    struct MicMonitor {
        Com<IAudioClient> client;
        Com<IAudioCaptureClient> capture;
        Com<IAudioMeterInformation> meter;
        std::wstring id;
        void Close(){if(client)client->Stop();capture.Reset();meter.Reset();client.Reset();id.clear();}
        ~MicMonitor(){Close();}
        void Open(IMMDevice* device,const std::atomic<int>& mode) {
            LPWSTR device_id=nullptr;
            if(FAILED(device->GetId(&device_id)))return;
            std::wstring next(device_id);CoTaskMemFree(device_id);
            if(next==id && client)return;
            Close();
            if(FAILED(device->Activate(__uuidof(IAudioClient),CLSCTX_ALL,nullptr,reinterpret_cast<void**>(client.Put()))))return;
            WAVEFORMATEX* format=nullptr;
            if(FAILED(client->GetMixFormat(&format))){Close();return;}
            const HRESULT initialized=client->Initialize(AUDCLNT_SHAREMODE_SHARED,0,1000000,0,format,nullptr);
            CoTaskMemFree(format);
            if(FAILED(initialized) || mode.load(std::memory_order_acquire)!=2 || FAILED(client->GetService(__uuidof(IAudioCaptureClient),reinterpret_cast<void**>(capture.Put()))) || FAILED(client->Start())){Close();return;}
            device->Activate(__uuidof(IAudioMeterInformation),CLSCTX_ALL,nullptr,reinterpret_cast<void**>(meter.Put()));
            id=std::move(next);
        }
        bool Peak(float& peak) {
            if(!client || !capture || !meter)return false;
            // Discard captured packets immediately. Only the endpoint's normalized peak is read;
            // microphone samples are never written to disk or transmitted to the game/network.
            for(int packets=0;packets<64;++packets) {
                UINT32 size=0;if(FAILED(capture->GetNextPacketSize(&size)) || size==0)break;
                BYTE* samples=nullptr;UINT32 frames=0;DWORD flags=0;
                if(FAILED(capture->GetBuffer(&samples,&frames,&flags,nullptr,nullptr)))break;
                capture->ReleaseBuffer(frames);
            }
            return SUCCEEDED(meter->GetPeakValue(&peak)) && std::isfinite(peak) && peak>=0.0f && peak<=1.0f;
        }
    };
    static void DeviceName(IMMDevice* device,char* target,size_t capacity) {
        Com<IPropertyStore> properties;
        if(FAILED(device->OpenPropertyStore(STGM_READ,properties.Put())))return;
        constexpr PROPERTYKEY friendly={ {0xa45c254e,0xdf1c,0x4efd,{0x80,0x20,0x67,0xd1,0x46,0xa8,0x50,0xe0}},14 };
        PROPVARIANT name{};
        if(SUCCEEDED(properties->GetValue(friendly,&name))) {
            if(name.vt==VT_LPWSTR && name.pwszVal)WideCharToMultiByte(CP_UTF8,0,name.pwszVal,-1,target,static_cast<int>(capacity),nullptr,nullptr);
            PropVariantClear(&name);
        }
    }
    void RefreshMic(IMMDeviceEnumerator* devices,MicMonitor& monitor,bool monitoring) {
        AudioSnapshot next=Read();next.ready=true;next.mic_available=false;next.mic_meter=false;next.mic_peak=0;next.input_count=0;
        std::strcpy(next.input,"Microphone unavailable");
        const float gain=mic_request.exchange(-1.0f);const int mute=mic_mute_request.exchange(-1);
        Com<IMMDeviceCollection> inputs;
        Com<IMMDevice> input;
        if(SUCCEEDED(devices->EnumAudioEndpoints(eCapture,DEVICE_STATE_ACTIVE,inputs.Put()))) {
            UINT count=0;inputs->GetCount(&count);next.input_count=count>0?static_cast<int>(count)+1:0;
            const int requested=input_request.exchange(-1);
            const bool changed=requested>=0;
            int selected=changed?requested:selected_input;if(selected<0 || selected>static_cast<int>(count))selected=0;
            if(!changed && !preferred_input.empty()) {
                selected=0;
                for(UINT i=0;i<count;++i) {
                    Com<IMMDevice> candidate;if(FAILED(inputs->Item(i,candidate.Put())))continue;
                    LPWSTR id=nullptr;if(FAILED(candidate->GetId(&id)))continue;
                    const bool match=preferred_input==id;CoTaskMemFree(id);
                    if(match){selected=static_cast<int>(i)+1;break;}
                }
            }
            selected_input=selected;
            next.input_index=selected;
            if(selected>0)inputs->Item(static_cast<UINT>(selected-1),input.Put());
            else devices->GetDefaultAudioEndpoint(eCapture,eConsole,input.Put());
            if(changed && input) {
                preferred_input.clear();
                if(selected>0){LPWSTR id=nullptr;if(SUCCEEDED(input->GetId(&id))){preferred_input=id;CoTaskMemFree(id);}}
                SaveInputPreference();
            }
        }
        if(input) {
            DeviceName(input.value,next.input,sizeof(next.input));
            Com<IAudioEndpointVolume> volume;
            if(SUCCEEDED(input->Activate(__uuidof(IAudioEndpointVolume),CLSCTX_ALL,nullptr,reinterpret_cast<void**>(volume.Put())))) {
                if(gain>=0)volume->SetMasterVolumeLevelScalar(std::clamp(gain,0.0f,1.0f),nullptr);
                if(mute>=0)volume->SetMute(mute!=0,nullptr);
                BOOL muted=FALSE;
                next.mic_available=SUCCEEDED(volume->GetMasterVolumeLevelScalar(&next.mic_volume));
                if(SUCCEEDED(volume->GetMute(&muted)))next.mic_muted=muted!=FALSE;
            }
            if(monitoring && active.load(std::memory_order_acquire)==2){monitor.Open(input.value,active);if(active.load(std::memory_order_acquire)==2)next.mic_meter=monitor.Peak(next.mic_peak);else monitor.Close();}
            else monitor.Close();
        } else monitor.Close();
        next.mic_monitoring=static_cast<bool>(monitor.client);
        std::lock_guard lock(mutex);snapshot=next;
    }
    void Refresh(IMMDeviceEnumerator* devices) {
        const float master=master_request.exchange(-1.0f),game=game_request.exchange(-1.0f);
        const int master_mute=master_mute_request.exchange(-1),game_mute=game_mute_request.exchange(-1);
        AudioSnapshot next=Read();
        next.ready=true;next.master_available=false;next.game_available=false;
        std::strcpy(next.output,"Audio controls unavailable");
        Com<IMMDevice> device;
        if(SUCCEEDED(devices->GetDefaultAudioEndpoint(eRender,eConsole,device.Put()))) {
            std::strcpy(next.output,"System default output");
            Com<IAudioEndpointVolume> volume;
            if(SUCCEEDED(device->Activate(__uuidof(IAudioEndpointVolume),CLSCTX_ALL,nullptr,reinterpret_cast<void**>(volume.Put())))) {
                if(master>=0.0f) volume->SetMasterVolumeLevelScalar(std::clamp(master,0.0f,1.0f),nullptr);
                if(master_mute>=0) volume->SetMute(master_mute!=0,nullptr);
                BOOL muted=FALSE;
                next.master_available=SUCCEEDED(volume->GetMasterVolumeLevelScalar(&next.master));
                if(SUCCEEDED(volume->GetMute(&muted)))next.master_muted=muted!=FALSE;
            }
            Com<IPropertyStore> properties;
            if(SUCCEEDED(device->OpenPropertyStore(STGM_READ,properties.Put()))) {
                // PKEY_Device_FriendlyName, spelled locally to avoid a new property-system link dependency.
                constexpr PROPERTYKEY friendly={ {0xa45c254e,0xdf1c,0x4efd,{0x80,0x20,0x67,0xd1,0x46,0xa8,0x50,0xe0}},14 };
                PROPVARIANT name{};
                if(SUCCEEDED(properties->GetValue(friendly,&name))) {
                    if(name.vt==VT_LPWSTR && name.pwszVal)WideCharToMultiByte(CP_UTF8,0,name.pwszVal,-1,next.output,sizeof(next.output),nullptr,nullptr);
                    PropVariantClear(&name);
                }
            }
        }
        // AnyPS5 may have more than one output session. Change only sessions belonging to this
        // game process, across all endpoints; do not change other applications' volume.
        Com<IMMDeviceCollection> outputs;
        if(SUCCEEDED(devices->EnumAudioEndpoints(eRender,DEVICE_STATE_ACTIVE,outputs.Put()))) {
            UINT count=0;outputs->GetCount(&count);
            for(UINT i=0;i<count;++i) {
                Com<IMMDevice> output;
                if(FAILED(outputs->Item(i,output.Put())))continue;
                Com<IAudioSessionManager2> manager;
                if(FAILED(output->Activate(__uuidof(IAudioSessionManager2),CLSCTX_ALL,nullptr,reinterpret_cast<void**>(manager.Put()))))continue;
                Com<IAudioSessionEnumerator> sessions;
                if(FAILED(manager->GetSessionEnumerator(sessions.Put())))continue;
                int total=0;sessions->GetCount(&total);
                for(int j=0;j<total;++j) {
                    Com<IAudioSessionControl> control;
                    if(FAILED(sessions->GetSession(j,control.Put())))continue;
                    Com<IAudioSessionControl2> process;
                    if(FAILED(control->QueryInterface(__uuidof(IAudioSessionControl2),reinterpret_cast<void**>(process.Put()))))continue;
                    DWORD pid=0;if(FAILED(process->GetProcessId(&pid))||pid!=GetCurrentProcessId())continue;
                    Com<ISimpleAudioVolume> session_volume;
                    if(FAILED(control->QueryInterface(__uuidof(ISimpleAudioVolume),reinterpret_cast<void**>(session_volume.Put()))))continue;
                    if(game>=0.0f)session_volume->SetMasterVolume(std::clamp(game,0.0f,1.0f),nullptr);
                    if(game_mute>=0)session_volume->SetMute(game_mute!=0,nullptr);
                    float gain=1.0f;BOOL muted=FALSE;
                    if(SUCCEEDED(session_volume->GetMasterVolume(&gain))) {
                        if(!next.game_available)next.game=gain;
                        next.game_available=true;
                    }
                    if(SUCCEEDED(session_volume->GetMute(&muted)))next.game_muted=muted!=FALSE;
                }
            }
        }
        std::lock_guard lock(mutex);snapshot=next;
    }
#endif
    const std::atomic<bool>* forced_closed=nullptr;
    std::jthread thread; // Last data member: worker joins before the state it uses is destroyed.
    void Run(std::stop_token stop) {
#if defined(_WIN32)
        const HRESULT initialized=CoInitializeEx(nullptr,COINIT_MULTITHREADED);
        Com<IMMDeviceEnumerator> devices;
        MicMonitor microphone;
        if(SUCCEEDED(initialized))CoCreateInstance(__uuidof(MMDeviceEnumerator),nullptr,CLSCTX_ALL,__uuidof(IMMDeviceEnumerator),reinterpret_cast<void**>(devices.Put()));
        LoadInputPreference();
#endif
        unsigned seen=0;
        while(!stop.stop_requested()) {
            std::unique_lock lock(mutex);
            if(active.load(std::memory_order_acquire))wake.wait_for(lock,std::chrono::milliseconds(active.load()==2?50:200),[&]{return stop.stop_requested()||revision.load()!=seen;});
            else wake.wait(lock,[&]{return stop.stop_requested()||revision.load()!=seen;});
            seen=revision.load();lock.unlock();
            if(stop.stop_requested())break;
            if(forced_closed && forced_closed->load(std::memory_order_acquire))active.store(0,std::memory_order_release);
            const int mode=active.load(std::memory_order_acquire);
#if defined(_WIN32)
            if(mode!=2 && microphone.client){microphone.Close();std::lock_guard guard(mutex);snapshot.mic_monitoring=false;snapshot.mic_peak=0;}
#endif
            if(!mode && master_request.load()<0 && game_request.load()<0 && master_mute_request.load()<0 && game_mute_request.load()<0 && mic_request.load()<0 && mic_mute_request.load()<0 && input_request.load()<0)continue;
#if defined(_WIN32)
            if(devices) {
                if(mode==2 || mic_request.load()>=0 || mic_mute_request.load()>=0 || input_request.load()>=0)RefreshMic(devices.value,microphone,mode==2);
                if(mode==1 || master_request.load()>=0 || game_request.load()>=0 || master_mute_request.load()>=0 || game_mute_request.load()>=0)Refresh(devices.value);
            }
            else {std::lock_guard guard(mutex);snapshot.ready=true;}
#else
            std::lock_guard guard(mutex);snapshot.ready=true;
#endif
        }
#if defined(_WIN32)
        microphone.Close();
        if(devices.value){devices.value->Release();devices.value=nullptr;}
        if(SUCCEEDED(initialized))CoUninitialize();
#endif
    }
    // Run checks its condition with the mutex held. Changing revision without it lets the notification
    // land between that check and the wait: the worker then sleeps for good and the destructor never joins.
    void Signal(){{std::lock_guard lock(mutex);revision.fetch_add(1);}wake.notify_one();}
public:
    explicit SystemAudio(const std::atomic<bool>* closed=nullptr):forced_closed(closed),thread([this](std::stop_token stop){Run(stop);}){}
    ~SystemAudio(){thread.request_stop();Signal();}
    void Active(int value){if(active.exchange(value)!=value)Signal();}
    AudioSnapshot Read(){std::lock_guard lock(mutex);return snapshot;}
    void Volume(bool master,float value){(master?master_request:game_request).store(std::clamp(value,0.0f,1.0f));Signal();}
    void Mute(bool master,bool value){(master?master_mute_request:game_mute_request).store(value?1:0);Signal();}
    void MicrophoneVolume(float value){mic_request.store(std::clamp(value,0.0f,1.0f));Signal();}
    void MicrophoneMute(bool value){mic_mute_request.store(value?1:0);Signal();}
    void MicrophoneInput(int value){input_request.store(std::max(0,value));Signal();}
};
}
