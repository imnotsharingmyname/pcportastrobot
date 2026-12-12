#include "hybrid/cheats/astroControlCentre.h"
#include "hybrid/cheats/astroControlCentreAudio.h"
#include "hybrid/cheats/astroCheatMenu.h"
#include "graphics/presentation/performanceOverlay.h"
#include "graphics/presentation/videoOut.h"
#include "graphics/presentation/window/hostInput.h"
#include "libs/controller.h"
#include "imgui.h"
#include <SDL3/SDL.h>
#include <chrono>
#include <cstdio>
#include <ctime>
#include <atomic>
#include <memory>
#include <thread>
#include <cmath>
#include <string>
#include <cstdlib>
#include <cstring>

namespace astro::cheats::centre {
namespace {
Model model;
float animation = 0.0f;
ImTextureRef artwork;
ImFont* centre_font = nullptr;
std::array<float,4> card_focus {1,0,0,0};
std::array<float,kPages> dock_focus {};
float activity_scroll=0.0f;
const auto session_start = std::chrono::steady_clock::now();
constexpr const char* titles[] = {"Home", "Accessories", "Performance", "Cheats", "Display", "Preferences", "Power", "Sound", "Microphone"};
constexpr ImU32 white = IM_COL32(240, 245, 255, 255);
constexpr ImU32 muted = IM_COL32(166, 181, 201, 255);

// Original synthesized tones, queued by a sleeping worker; no audio-device operations on the renderer.
class NavigationAudio {
    std::atomic<unsigned> sequence {0};
    std::atomic<bool> select {false};
    std::jthread worker {[this](std::stop_token stop) {
        SDL_AudioStream* stream=nullptr;
        bool attempted=false,owns_audio=false;
        unsigned seen=0;
        while(!stop.stop_requested()) {
            sequence.wait(seen,std::memory_order_acquire);
            seen=sequence.load(std::memory_order_acquire);
            if(stop.stop_requested()) break;
            if(!attempted) {
                attempted=true;owns_audio=SDL_WasInit(SDL_INIT_AUDIO)==0;
                if(!owns_audio || SDL_InitSubSystem(SDL_INIT_AUDIO)) {
                    SDL_AudioSpec spec {SDL_AUDIO_F32,1,48000};
                    stream=SDL_OpenAudioDeviceStream(SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK,&spec,nullptr,nullptr);
                    if(stream) SDL_ResumeAudioStreamDevice(stream);
                } else owns_audio=false;
            }
            if(!stream || SDL_GetAudioStreamQueued(stream)>9600) continue;
            std::array<float,2400> samples{};
            const float frequency=select.load(std::memory_order_relaxed)?880.0f:620.0f;
            for(size_t i=0;i<samples.size();++i) {
                const float t=static_cast<float>(i)/samples.size();
                samples[i]=.035f*std::sin(6.2831853f*frequency*i/48000.0f)*std::sin(3.14159265f*t);
            }
            SDL_PutAudioStreamData(stream,samples.data(),static_cast<int>(sizeof(samples)));
        }
        if(stream) SDL_DestroyAudioStream(stream);
        if(owns_audio) SDL_QuitSubSystem(SDL_INIT_AUDIO);
    }};
public:
    ~NavigationAudio() {worker.request_stop();sequence.fetch_add(1,std::memory_order_release);sequence.notify_one();}
    void Play(bool confirm) {select.store(confirm,std::memory_order_relaxed);sequence.fetch_add(1,std::memory_order_release);sequence.notify_one();}
};
std::unique_ptr<NavigationAudio> audio;
std::atomic<bool> audio_forced_closed {false};
std::unique_ptr<SystemAudio> system_audio;
bool preferences_loaded=false;

bool ApplyAudio(Action action,int direction=1) {
    if(action!=Action::MasterVolume && action!=Action::GameVolume && action!=Action::MasterMute && action!=Action::GameMute && action!=Action::MicrophoneInput && action!=Action::MicrophoneVolume && action!=Action::MicrophoneMute)return false;
    if(!system_audio)return true;
    const auto state=system_audio->Read();
    if(action==Action::MasterVolume && state.master_available)system_audio->Volume(true,state.master+direction*.05f);
    if(action==Action::GameVolume && state.game_available)system_audio->Volume(false,state.game+direction*.05f);
    if(action==Action::MasterMute && state.master_available)system_audio->Mute(true,!state.master_muted);
    if(action==Action::GameMute && state.game_available)system_audio->Mute(false,!state.game_muted);
    if(action==Action::MicrophoneInput && state.input_count>0)system_audio->MicrophoneInput((state.input_index+direction+state.input_count)%state.input_count);
    if(action==Action::MicrophoneVolume && state.mic_available)system_audio->MicrophoneVolume(state.mic_volume+direction*.05f);
    if(action==Action::MicrophoneMute && state.mic_available)system_audio->MicrophoneMute(!state.mic_muted);
    return true;
}

void SavePreferences() {
    char data[256]{};
    const int count=std::snprintf(data,sizeof(data),"3 %d %d %d %u %d %d %d %d %d %d %d %d %d\n",model.scale,model.reduced_motion,model.sounds,model.hidden,
        static_cast<int>(model.order[0]),static_cast<int>(model.order[1]),static_cast<int>(model.order[2]),static_cast<int>(model.order[3]),static_cast<int>(model.order[4]),static_cast<int>(model.order[5]),static_cast<int>(model.order[6]),static_cast<int>(model.order[7]),static_cast<int>(model.order[8]));
    const char* base=SDL_GetBasePath();
    if(!base) return;
    const std::string path=std::string(base)+"astrohybrid-control-centre.ini";
    if(auto* file=SDL_IOFromFile(path.c_str(),"wb")) {SDL_WriteIO(file,data,count);SDL_CloseIO(file);}
}
void LoadPreferences() {
    if(preferences_loaded) return;
    preferences_loaded=true;
    const char* base=SDL_GetBasePath();if(!base)return;
    const std::string path=std::string(base)+"astrohybrid-control-centre.ini";
    auto* file=SDL_IOFromFile(path.c_str(),"rb");if(!file)return;
    char data[256]{};SDL_ReadIO(file,data,sizeof(data)-1);SDL_CloseIO(file);
    int version=0,scale=100,motion=0,sounds=1,order[kPages]{};unsigned hidden=0;
    const int fields=std::sscanf(data,"%d %d %d %d %u %d %d %d %d %d %d %d %d %d",&version,&scale,&motion,&sounds,&hidden,
        &order[0],&order[1],&order[2],&order[3],&order[4],&order[5],&order[6],&order[7],&order[8]);
    if((version<1 || version>3 || fields!=version+11) || scale<85 || scale>125) return;
    if(version==1)order[7]=static_cast<int>(Page::Sound);
    if(version<=2)order[8]=static_cast<int>(Page::Microphone);
    unsigned found=0;for(int value:order) {if(value<0 || value>=kPages || (found&(1u<<value)))return;found|=1u<<value;}
    model.scale=scale;model.reduced_motion=motion!=0;model.sounds=sounds!=0;
    model.hidden=hidden&((1u<<1)|(1u<<2)|(1u<<3)|(1u<<4)|(1u<<7)|(1u<<8));
    for(int i=0;i<kPages;++i)model.order[i]=static_cast<Page>(order[i]);
}

const char* ControllerStatus() {
    static char text[192] = "Keyboard / mouse";
    static int previous = -9999;
    static double next = 0.0;
    const double now = ImGui::GetTime();
    const int id = Libs::Controller::GetActiveControllerId();
    if (id == previous && now < next) return text;
    previous = id; next = now+1.0;
    model.speaker_available=false;model.rumble_available=false;model.triggers_available=false;
    if (id <= 0 || id == Libs::Controller::HOST_INPUT_CONTROLLER_ID) {
        std::snprintf(text,sizeof(text),"Keyboard / mouse"); return text;
    }
    SDL_Gamepad* pad = SDL_GetGamepadFromID(static_cast<SDL_JoystickID>(id));
    if (pad == nullptr) { std::snprintf(text,sizeof(text),"Keyboard / mouse"); return text; }
    const bool dualsense=SDL_GetGamepadType(pad)==SDL_GAMEPAD_TYPE_PS5;
    model.speaker_available=dualsense;
    model.triggers_available=dualsense;
    model.rumble_available=dualsense || SDL_GetBooleanProperty(SDL_GetGamepadProperties(pad),SDL_PROP_GAMEPAD_CAP_RUMBLE_BOOLEAN,false);
    int percent = -1;
    const auto power = SDL_GetGamepadPowerInfo(pad,&percent);
    const auto connected = SDL_GetGamepadConnectionState(pad);
    const char* connection = connected == SDL_JOYSTICK_CONNECTION_WIRED ? "USB" :
        connected == SDL_JOYSTICK_CONNECTION_WIRELESS ? "Wireless" : "Connected";
    const char* name=SDL_GetGamepadName(pad);if(!name)name="Controller";
    if (percent >= 0 && percent <= 100)
        std::snprintf(text,sizeof(text),"%.56s | %s | %d%%%s",name,connection,percent,power==SDL_POWERSTATE_CHARGING?" (charging)":"");
    else std::snprintf(text,sizeof(text),"%.56s | %s | Battery unavailable",name,connection);
    return text;
}

void Icon(ImDrawList* draw, ImVec2 at, int icon, float s, ImU32 color) {
    const float r = 12.0f * s;
    if (icon == 0) {
        draw->AddTriangleFilled({at.x-r*1.1f,at.y-r*.1f},{at.x,at.y-r*1.1f},{at.x+r*1.1f,at.y-r*.1f},color);
        draw->AddRectFilled({at.x-r*.75f,at.y-r*.15f},{at.x+r*.75f,at.y+r},color,1*s);
        draw->AddRectFilled({at.x-r*.2f,at.y+r*.25f},{at.x+r*.2f,at.y+r},IM_COL32(14,17,23,235));
    }
    if (icon == 1) {
        draw->AddRect({at.x-r*1.4f,at.y-r*.8f},{at.x+r*1.4f,at.y+r*.8f},color,6*s,0,2*s);
        draw->AddLine({at.x-r,at.y},{at.x,at.y},color,2*s);
        draw->AddLine({at.x-r*.5f,at.y-r*.5f},{at.x-r*.5f,at.y+r*.5f},color,2*s);
        draw->AddCircleFilled({at.x+r*.8f,at.y-r*.2f},2*s,color);
    }
    if (icon == 2) {
        draw->AddLine({at.x-r,at.y+r},{at.x-r,at.y-r},color,2*s);
        draw->AddLine({at.x-r,at.y+r},{at.x+r,at.y+r},color,2*s);
        draw->AddLine({at.x-r*.7f,at.y+r*.4f},{at.x,at.y-r*.3f},color,2*s);
        draw->AddLine({at.x,at.y-r*.3f},{at.x+r*.4f,at.y},color,2*s);
        draw->AddLine({at.x+r*.4f,at.y},{at.x+r,at.y-r},color,2*s);
    }
    if (icon == 3) {
        draw->AddQuadFilled({at.x,at.y-r*1.3f},{at.x+r*.5f,at.y},{at.x,at.y+r*1.3f},{at.x-r*.5f,at.y},color);
        draw->AddLine({at.x-r,at.y},{at.x+r,at.y},color,2*s);
    }
    if (icon == 4) {
        draw->AddRect({at.x-r*1.3f,at.y-r},{at.x+r*1.3f,at.y+r*.6f},color,3*s,0,2*s);
        draw->AddLine({at.x,at.y+r*.6f},{at.x,at.y+r*1.2f},color,2*s);
        draw->AddLine({at.x-r*.6f,at.y+r*1.2f},{at.x+r*.6f,at.y+r*1.2f},color,2*s);
    }
    if (icon == 5) {
        draw->AddCircle(at,r,color,16,2*s);
        draw->AddCircle(at,r*.3f,color,12,2*s);
        for(int i=0;i<8;++i) {const float a=i*.785398f;draw->AddLine({at.x+std::cos(a)*r,at.y+std::sin(a)*r},{at.x+std::cos(a)*r*1.3f,at.y+std::sin(a)*r*1.3f},color,2*s);}
    }
    if (icon == 6) {
        draw->PathArcTo(at,r, -1.0f,4.14f,24); draw->PathStroke(color,0,2*s);
        draw->AddLine({at.x,at.y-r*1.4f},{at.x,at.y},color,2*s);
    }
    if(icon==7) {
        draw->AddRectFilled({at.x-r,at.y-r*.35f},{at.x-r*.35f,at.y+r*.35f},color);
        draw->AddTriangleFilled({at.x-r*.4f,at.y},{at.x+r*.15f,at.y-r},{at.x+r*.15f,at.y+r},color);
        draw->PathArcTo({at.x-r*.25f,at.y},r*1.05f,-.7f,.7f,12);draw->PathStroke(color,0,2*s);
        draw->PathArcTo({at.x-r*.25f,at.y},r*1.5f,-.7f,.7f,12);draw->PathStroke(color,0,2*s);
    }
    if(icon==8) {
        draw->AddRectFilled({at.x-r*.35f,at.y-r},{at.x+r*.35f,at.y+r*.3f},color,r*.35f);
        draw->PathArcTo({at.x,at.y},r*.75f,0,3.14159265f,16);draw->PathStroke(color,0,2*s);
        draw->AddLine({at.x,at.y+r*.75f},{at.x,at.y+r*1.3f},color,2*s);
        draw->AddLine({at.x-r*.5f,at.y+r*1.3f},{at.x+r*.5f,at.y+r*1.3f},color,2*s);
    }
}
}


void Open() {
    audio_forced_closed.store(false,std::memory_order_release);
    LoadPreferences();model.Open();animation=0.0f;activity_scroll=0.0f;
    // Developer-only captures enter real panels without injecting desktop/controller input.
    const char* diagnostic=std::getenv("ASTROHYBRID_CONTROL_CENTRE_START_OPEN");
    const char* page=std::getenv("ASTROHYBRID_CONTROL_CENTRE_START_PAGE");
    if(diagnostic && std::strcmp(diagnostic,"1")==0 && page) {
        if(std::strcmp(page,"sound")==0){model.page=Page::Sound;model.panel=true;}
        if(std::strcmp(page,"microphone")==0){model.page=Page::Microphone;model.panel=true;}
        if(std::strcmp(page,"accessories")==0){model.page=Page::Controller;model.panel=true;}
        if(std::strcmp(page,"preferences")==0){model.page=Page::Preferences;model.panel=true;}
    }
}
void SetArtwork(const ImTextureRef& texture) { artwork=texture; }
void SetFont(ImFont* font) { centre_font=font;if(!font){audio.reset();system_audio.reset();} }
void DeactivateAudio() { audio_forced_closed.store(true,std::memory_order_release); }
Action Navigate(menu::Command command) {
    const bool preferences_changed=model.customizing || (model.panel && model.page==Page::Preferences);
    auto action=model.Navigate(command);
    if(ApplyAudio(action,command==menu::Command::Left?-1:1))action=Action::None;
    if(model.sounds && command!=menu::Command::None && SDL_WasInit(SDL_INIT_VIDEO)) {if(!audio)audio=std::make_unique<NavigationAudio>();audio->Play(command==menu::Command::Confirm);}
    if(action==Action::Close || preferences_changed)SavePreferences();
    return action;
}

Action Draw(bool closing) {
    auto& io=ImGui::GetIO();
    const auto l=ComputeLayout(io.DisplaySize.x,io.DisplaySize.y);
    const float s=l.scale*static_cast<float>(model.scale)/100.0f;
    animation=std::clamp(animation+(closing?-1.0f:1.0f)*std::min(io.DeltaTime,.05f)/.18f,0.0f,1.0f);
    const float ease=model.reduced_motion?1.0f:1.0f-std::pow(1.0f-animation,3.0f);
    const float slide=(1.0f-ease)*32*s;
    auto* background=ImGui::GetBackgroundDrawList();
    // Keep the scene visible. The lower vignette is the canvas for the floating dock.
    background->AddRectFilledMultiColor({0,0},io.DisplaySize,
        IM_COL32(0,0,0,static_cast<int>(18*ease)),IM_COL32(0,0,0,static_cast<int>(18*ease)),
        IM_COL32(0,0,0,static_cast<int>(242*ease)),IM_COL32(0,0,0,static_cast<int>(242*ease)));
    ImGui::SetNextWindowPos({0,0}); ImGui::SetNextWindowSize(io.DisplaySize);
    ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding,{0,0});
    ImGui::PushStyleVar(ImGuiStyleVar_WindowBorderSize,0);
    ImGui::PushFont(centre_font,19*s);
    constexpr auto flags=ImGuiWindowFlags_NoDecoration|ImGuiWindowFlags_NoBackground|ImGuiWindowFlags_NoSavedSettings|ImGuiWindowFlags_NoMove|ImGuiWindowFlags_NoNav;
    ImGui::Begin("##astro_control_centre",nullptr,flags); ImGui::BeginDisabled(closing);
    auto* draw=ImGui::GetWindowDrawList(); const int first_vertex=draw->VtxBuffer.Size;
    Action action=Action::None;
    const bool audio_panel=model.panel && !closing && (model.page==Page::Sound || model.page==Page::Microphone);
    if(audio_panel && SDL_WasInit(SDL_INIT_VIDEO) && !system_audio)system_audio=std::make_unique<SystemAudio>(&audio_forced_closed);
    if(system_audio)system_audio->Active(audio_panel?(model.page==Page::Microphone?2:1):0);
    static std::time_t previous_clock=0;
    static char time[48]{},date[64]{};
    const std::time_t clock=std::time(nullptr); std::tm local{};
    if(clock!=previous_clock) {previous_clock=clock;
#if defined(_WIN32)
    localtime_s(&local,&clock);
#else
    localtime_r(&clock,&local);
#endif
    std::strftime(time,sizeof(time),"%H:%M",&local);
    std::strftime(date,sizeof(date),"%a, %d %b %Y",&local);}
    ImGui::PushFont(centre_font,23*s);
    draw->AddText({io.DisplaySize.x-41*s-ImGui::CalcTextSize(time).x,29*s},IM_COL32(0,0,0,180),time);
    draw->AddText({io.DisplaySize.x-42*s-ImGui::CalcTextSize(time).x,28*s},white,time);
    ImGui::PopFont();
    ImGui::PushFont(centre_font,12*s);draw->AddText({io.DisplaySize.x-41*s-ImGui::CalcTextSize(date).x,59*s},IM_COL32(0,0,0,210),date);draw->AddText({io.DisplaySize.x-42*s-ImGui::CalcTextSize(date).x,58*s},white,date);ImGui::PopFont();
    const bool activities=!model.panel || model.page==Page::Resume;
    if(activities) {
        constexpr const char* names[]={"Resume game","Performance","Gameplay cheats","Controller"};
        constexpr const char* notes[]={"Continue your adventure","Frame times and hardware","Available gameplay options","Connection and controls"};
        const float bottom=io.DisplaySize.y-123*s+slide;
        const float blend=model.reduced_motion?1.0f:1.0f-std::exp(-15.0f*std::min(io.DeltaTime,.05f));
        for(int i=0;i<4;++i)card_focus[i]+=(static_cast<float>(model.page==Page::Resume && model.row==i)-card_focus[i])*blend;
        const float target=ActivityScrollTarget(l.width,s,card_focus,model.row);
        activity_scroll+=(target-activity_scroll)*blend;
        ImGui::PushClipRect({l.left-4*s,0},{l.left+l.width+4*s,io.DisplaySize.y},true);
        float x=l.left-activity_scroll;
        for(int i=0;i<4;++i) {
            const bool selected=(model.page==Page::Resume && model.row==i);
            const float focus=card_focus[i],w=(240+54*focus)*s,h=(266+90*focus)*s;
            const ImVec2 a{x,bottom-h},b{x+w,bottom};
            draw->AddRectFilled({a.x-2*s,a.y+6*s},{b.x+2*s,b.y+6*s},IM_COL32(0,0,0,65),13*s);
            draw->AddRectFilled(a,b,IM_COL32(20,25,34,242),12*s);
            if(artwork._TexData || artwork._TexID) {
                const float crop=std::max(0.0f,(1.0f-w/h)*.5f);
                draw->AddImageRounded(artwork,a,b,{crop,0},{1-crop,1},IM_COL32(255,255,255,200),12*s);
            } else {
                draw->AddRectFilledMultiColor(a,b,IM_COL32(26,64,106,255),IM_COL32(29,85,117,255),IM_COL32(7,15,29,255),IM_COL32(7,15,29,255));
                Icon(draw,{x+w*.5f,a.y+h*.42f},i==0?0:i==1?2:i==2?3:1,3*s,white);
            }
            draw->AddRectFilledMultiColor({a.x,a.y+h*.22f},b,IM_COL32(0,0,0,0),IM_COL32(0,0,0,0),IM_COL32(4,8,16,250),IM_COL32(4,8,16,250));
            if(selected) {
                draw->AddRect({a.x-3*s,a.y-3*s},{b.x+3*s,b.y+3*s},IM_COL32(242,245,255,120),15*s,0,2*s);
                draw->AddRect(a,b,IM_COL32(242,245,255,230),12*s,0,1*s);
            }
            ImGui::PushFont(centre_font,12*s);
            draw->AddText({x+17*s,a.y+19*s},white,"ASTROHYBRID");
            draw->AddText({x+17*s,b.y-82*s},muted,"ASTRO BOT");
            ImGui::PopFont();
            ImGui::PushFont(centre_font,21*s);
            draw->AddText({x+17*s,b.y-57*s},white,names[i]);
            ImGui::PopFont();
            ImGui::PushFont(centre_font,12*s);
            char session[64]{};
            const auto minutes=std::chrono::duration_cast<std::chrono::minutes>(std::chrono::steady_clock::now()-session_start).count();
            std::snprintf(session,sizeof(session),"This session  %lldh %02lldm",static_cast<long long>(minutes/60),static_cast<long long>(minutes%60));
            draw->AddText({x+17*s,b.y-26*s},muted,i==0?session:notes[i]);
            ImGui::PopFont();
            ImGui::SetCursorScreenPos(a);ImGui::PushID(200+i);
            if(ImGui::InvisibleButton("activity",{w,h})) {
                model.page=Page::Resume;model.panel=true;model.row=i;action=model.Activate(true);
            }
            ImGui::PopID(); x+=w+10*s;
        }
        ImGui::PopClipRect();
        ImGui::PushFont(centre_font,13*s);
        char hint[128]{};
        std::snprintf(hint,sizeof(hint),"%s    %s    Options / Tab: customize",model.panel?"Down  Control centre":"Up  Activities",menu::NavigationPrompt());
        draw->AddText({l.left,io.DisplaySize.y-101*s+slide},white,hint);
        ImGui::PopFont();
    } else {
        const float w=(model.page==Page::Sound || model.page==Page::Microphone?520:470)*s,h=(model.page==Page::Controller || model.page==Page::Preferences || model.page==Page::Sound || model.page==Page::Microphone || model.page==Page::Performance?366:320)*s;
        int dock_count=0,selected_slot=0;
        for(auto page:model.order)if(model.Visible(page)){if(page==model.page)selected_slot=dock_count;++dock_count;}
        const float dock_width=dock_count*72*s,dock_left=(io.DisplaySize.x-dock_width)*.5f;
        const float anchor=dock_left+(selected_slot+.5f)*72*s;
        const float x=std::clamp(anchor-w*.5f,l.left,l.left+l.width-w);
        const float y=l.dock_y-28*s-h+slide;
        const ImVec2 a{x,y},b{x+w,y+h};
        draw->AddRectFilled({a.x-2*s,a.y+6*s},{b.x+2*s,b.y+6*s},IM_COL32(0,0,0,55),13*s);
        draw->AddRectFilled(a,b,IM_COL32(22,25,31,232),12*s);
        ImGui::PushFont(centre_font,18*s);draw->AddText({x+22*s,y+20*s},muted,titles[static_cast<int>(model.page)]);ImGui::PopFont();
        const char* labels[4]{};const char* values[4]{};char numbers[4][32]{};int rows=0;
        AudioSnapshot sound=system_audio?system_audio->Read():AudioSnapshot{};
        if(model.page==Page::Controller) {
            ImGui::PushFont(centre_font,12*s);draw->AddText({x+22*s,y+51*s},muted,ControllerStatus());ImGui::PopFont();
            labels[0]="Speaker volume";labels[1]="Vibration";labels[2]="Adaptive triggers";labels[3]="Mouse sensitivity";rows=4;
            const bool supported[]={model.speaker_available,model.rumble_available,model.triggers_available};
            for(int i=0;i<3;++i) {std::snprintf(numbers[i],sizeof(numbers[i]),"%.0f%%",Libs::Controller::GetSettingScale(static_cast<Libs::Controller::Setting>(i))*100);values[i]=supported[i]?numbers[i]:"Unavailable";}
            std::snprintf(numbers[3],sizeof(numbers[3]),"%.1fx",Libs::Graphics::HostInputMouseSensitivity());values[3]=numbers[3];
        } else if(model.page==Page::Performance) {
            labels[0]="FPS counter";labels[1]="Detailed monitoring";labels[2]="Frame limit";labels[3]="Physics step";rows=4;
            values[0]=Libs::Graphics::PerformanceOverlayEnabled()?"On":"Off";values[1]="Toggle";
            values[2]=Libs::VideoOut::FrameLimitLabel();if(!values[2])values[2]="Launch controlled";
            model.physics_available=Libs::VideoOut::FixedPhysicsStepAvailable();
            values[3]=model.physics_available?(Libs::VideoOut::FixedPhysicsStepEnabled()?"60 Hz fixed":"Real-time"):"Unavailable";
        } else if(model.page==Page::Display) {labels[0]="Fullscreen / windowed";values[0]="Toggle";rows=1;}
        else if(model.page==Page::Sound) {
            model.audio_master=sound.master_available;model.audio_game=sound.game_available;
            ImGui::PushFont(centre_font,12*s);draw->PushClipRect({x+22*s,y+48*s},{x+w-22*s,y+73*s},true);draw->AddText({x+22*s,y+51*s},muted,sound.ready?sound.output:"Connecting to audio...");draw->PopClipRect();ImGui::PopFont();
            labels[0]="System output volume";labels[1]="Game volume";labels[2]="Mute system output";labels[3]="Mute game";rows=4;
            std::snprintf(numbers[0],sizeof(numbers[0]),"%.0f%%",sound.master*100);std::snprintf(numbers[1],sizeof(numbers[1]),"%.0f%%",sound.game*100);
            values[0]=sound.master_available?numbers[0]:"Unavailable";values[1]=sound.game_available?numbers[1]:"Unavailable";
            values[2]=sound.master_available?(sound.master_muted?"On":"Off"):"Unavailable";values[3]=sound.game_available?(sound.game_muted?"On":"Off"):"Unavailable";
        }
        else if(model.page==Page::Microphone) {
            model.microphone=sound.mic_available;model.microphone_input=sound.input_count>0;
            ImGui::PushFont(centre_font,12*s);draw->PushClipRect({x+22*s,y+48*s},{x+w-22*s,y+73*s},true);draw->AddText({x+22*s,y+51*s},muted,sound.input);draw->PopClipRect();ImGui::PopFont();
            labels[0]="Input device";labels[1]="Microphone gain";labels[2]="Mute microphone";rows=3;
            std::snprintf(numbers[0],sizeof(numbers[0]),sound.input_index==0?"Default":"%d / %d",sound.input_index,sound.input_count-1);
            std::snprintf(numbers[1],sizeof(numbers[1]),"%.0f%%",sound.mic_volume*100);
            values[0]=sound.input_count>0?numbers[0]:"Unavailable";values[1]=sound.mic_available?numbers[1]:"Unavailable";values[2]=sound.mic_available?(sound.mic_muted?"On":"Off"):"Unavailable";
            ImGui::PushFont(centre_font,12*s);
            if(sound.mic_meter && sound.mic_monitoring) {
                draw->AddText({x+22*s,y+h-75*s},muted,"Input level");
                draw->AddRectFilled({x+125*s,y+h-69*s},{x+w-25*s,y+h-63*s},IM_COL32(75,80,90,220),3*s);
                draw->AddRectFilled({x+125*s,y+h-69*s},{x+(125+(w/s-150)*std::clamp(sound.mic_peak,0.0f,1.0f))*s,y+h-63*s},white,3*s);
            } else draw->AddText({x+22*s,y+h-75*s},muted,"Input meter unavailable (device or OS access)");
            draw->AddText({x+22*s,y+h-34*s},muted,"Local monitor only; no audio is saved or sent to the game.");ImGui::PopFont();
        }
        else if(model.page==Page::Preferences) {
            labels[0]="Interface scale";labels[1]="Reduced animations";labels[2]="Navigation sounds";labels[3]="Customize control bar";rows=4;
            std::snprintf(numbers[0],sizeof(numbers[0]),"%d%%",model.scale);values[0]=numbers[0];values[1]=model.reduced_motion?"On":"Off";values[2]=model.sounds?"On":"Off";values[3]="Arrange / hide";
        }
        else {labels[0]="Cancel and resume";labels[1]="Quit game";rows=2;}
        for(int i=0;i<rows;++i) {
            const float top=y+82*s+i*61*s;
            ImGui::SetCursorScreenPos({x+5*s,top});ImGui::PushID(i);
            const bool available=model.page==Page::Sound?(i%2==0?sound.master_available:sound.game_available):model.page==Page::Microphone?(i==0?sound.input_count>0:sound.mic_available):model.page==Page::Controller?(i==0?model.speaker_available:i==1?model.rumble_available:i==2?model.triggers_available:true):model.page==Page::Performance && i==3?model.physics_available:true;
            ImGui::BeginDisabled(!available);
            const bool click=ImGui::InvisibleButton("row",{w-10*s,56*s});
            const bool dragging=ImGui::IsItemActive() && io.MouseDown[0];
            ImGui::EndDisabled();
            if(model.row==i || ImGui::IsItemHovered()) {
                draw->AddRectFilled({x+5*s,top},{x+w-5*s,top+56*s},IM_COL32(255,255,255,9),3*s);
                if(model.row==i)draw->AddRect({x+5*s,top},{x+w-5*s,top+56*s},IM_COL32(234,236,244,225),3*s,0,1.5f*s);
            }
            ImGui::PushFont(centre_font,21*s);
            draw->AddText({x+24*s,top+16*s},available?white:muted,labels[i]);
            ImGui::PopFont();
            const bool toggle=available && values[i] && (std::strcmp(values[i],"On")==0 || std::strcmp(values[i],"Off")==0);
            if(toggle) {
                const bool on=std::strcmp(values[i],"On")==0;
                const float right=x+w-24*s,cy=top+29*s;
                draw->AddRectFilled({right-42*s,cy-11*s},{right,cy+11*s},on?IM_COL32(224,229,238,255):IM_COL32(74,79,89,255),11*s);
                draw->AddCircleFilled({right-(on?11:31)*s,cy},8*s,on?IM_COL32(34,39,48,255):IM_COL32(174,181,194,255));
            } else if(values[i]) {ImGui::PushFont(centre_font,17*s);draw->AddText({x+w-24*s-ImGui::CalcTextSize(values[i]).x,top+18*s},muted,values[i]);ImGui::PopFont();}
            const bool slider=available && ((model.page==Page::Sound && i<2) || (model.page==Page::Microphone && i==1));
            if(slider) {
                const float left=x+255*s,right=x+w-85*s,value=model.page==Page::Microphone?sound.mic_volume:i==0?sound.master:sound.game;
                draw->AddLine({left,top+29*s},{right,top+29*s},IM_COL32(110,115,125,180),3*s);
                draw->AddLine({left,top+29*s},{left+(right-left)*value,top+29*s},white,3*s);
                draw->AddCircleFilled({left+(right-left)*value,top+29*s},5*s,white);
                if((click||dragging) && system_audio && io.MousePos.x>=left) {model.row=i;if(model.page==Page::Microphone)system_audio->MicrophoneVolume((io.MousePos.x-left)/(right-left));else system_audio->Volume(i==0,(io.MousePos.x-left)/(right-left));}
            } else if(click){model.row=i;action=model.Activate(true);if(model.page==Page::Preferences)SavePreferences();}
            ImGui::PopID();
        }
        if(model.page==Page::Display || model.page==Page::Power) {
            const char* note=model.page==Page::Power?"Unsaved progress may be lost.":"Resolution, upscaling, lighting and frame generation";
            ImGui::PushFont(centre_font,13*s);draw->AddText({x+22*s,y+h-70*s},muted,note);
            if(model.page==Page::Display)draw->AddText({x+22*s,y+h-46*s},muted,"use launcher settings and require a game restart.");
            ImGui::PopFont();
        }
    }
    // The dock floats directly over the lower vignette, matching the reference layout.
    int visible=0;for(auto page:model.order)if(model.Visible(page))++visible;
    const float slot=72*s,dock_width=slot*visible,dock_left=(io.DisplaySize.x-dock_width)*.5f;
    const float dock_y=l.dock_y+slide;
    int dock_position=0;
    for(auto page:model.order) {
        if(!model.Visible(page))continue;
        const int i=static_cast<int>(page);
        const float x=dock_left+dock_position++*slot;const bool selected=model.page==page;
        ImGui::SetCursorScreenPos({x,dock_y});ImGui::PushID(100+i);
        const bool click=ImGui::InvisibleButton("dock",{slot,60*s});
        dock_focus[i]+=(static_cast<float>(selected)-dock_focus[i])*(model.reduced_motion?1.0f:1.0f-std::exp(-18.0f*std::min(io.DeltaTime,.05f)));
        const float focus=dock_focus[i];
        if(!model.panel && focus>.001f)draw->AddCircleFilled({x+slot*.5f,dock_y+23*s},(22+2*focus)*s,IM_COL32(255,255,255,static_cast<int>(22*focus)));
        Icon(draw,{x+slot*.5f,dock_y+23*s},i,s,IM_COL32(static_cast<int>(160+80*focus),static_cast<int>(164+81*focus),static_cast<int>(174+81*focus),static_cast<int>(190+65*focus)));
        if(model.customizing && (model.hidden&(1u<<i)))draw->AddLine({x+18*s,dock_y+10*s},{x+54*s,dock_y+36*s},muted,2*s);
        if(selected) {ImGui::PushFont(centre_font,11*s);draw->AddText({x+(slot-ImGui::CalcTextSize(titles[i]).x)*.5f,dock_y+45*s},white,titles[i]);ImGui::PopFont();}
        if(click){model.page=page;model.panel=false;model.row=0;action=model.Navigate(menu::Command::Confirm);}
        ImGui::PopID();
    }
    if(model.customizing) {ImGui::PushFont(centre_font,13*s);draw->AddText({l.left,l.dock_y-28*s},white,"Up/Down: choose  Left/Right: move  Confirm: hide/show  Back: done");ImGui::PopFont();}
    if(ApplyAudio(action))action=Action::None;
    if(action==Action::Close)SavePreferences();
    for(int i=first_vertex;i<draw->VtxBuffer.Size;++i) {
        auto& color=draw->VtxBuffer[i].col;color=(color&0x00ffffffu)|(static_cast<ImU32>((color>>24)*ease)<<24);
    }
    ImGui::EndDisabled();ImGui::End();ImGui::PopFont();ImGui::PopStyleVar(2);
    return action;
}
} // namespace astro::cheats::centre
