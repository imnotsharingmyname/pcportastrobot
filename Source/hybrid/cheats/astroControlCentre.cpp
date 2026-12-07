#include "hybrid/cheats/astroControlCentre.h"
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

namespace astro::cheats::centre {
namespace {
Model model;
float animation = 0.0f;
ImTextureRef artwork;
ImFont* centre_font = nullptr;
float card_focus[4] = {1,0,0,0};
const auto session_start = std::chrono::steady_clock::now();
constexpr const char* titles[] = {"Home", "Controller", "Performance", "Cheats", "Display", "Power"};
constexpr ImU32 white = IM_COL32(240, 245, 255, 255);
constexpr ImU32 muted = IM_COL32(166, 181, 201, 255);

const char* ControllerStatus() {
    static char text[96] = "Keyboard / mouse";
    static int previous = -9999;
    static double next = 0.0;
    const double now = ImGui::GetTime();
    const int id = Libs::Controller::GetActiveControllerId();
    if (id == previous && now < next) return text;
    previous = id; next = now+1.0;
    if (id <= 0 || id == Libs::Controller::HOST_INPUT_CONTROLLER_ID) {
        std::snprintf(text,sizeof(text),"Keyboard / mouse"); return text;
    }
    SDL_Gamepad* pad = SDL_GetGamepadFromID(static_cast<SDL_JoystickID>(id));
    if (pad == nullptr) { std::snprintf(text,sizeof(text),"Keyboard / mouse"); return text; }
    int percent = -1;
    const auto power = SDL_GetGamepadPowerInfo(pad,&percent);
    const auto connected = SDL_GetGamepadConnectionState(pad);
    const char* connection = connected == SDL_JOYSTICK_CONNECTION_WIRED ? "USB" :
        connected == SDL_JOYSTICK_CONNECTION_WIRELESS ? "Wireless" : "Connected";
    if (percent >= 0 && percent <= 100)
        std::snprintf(text,sizeof(text),"%s  |  Battery %d%%%s",connection,percent,power==SDL_POWERSTATE_CHARGING?" (charging)":"");
    else std::snprintf(text,sizeof(text),"%s  |  Battery unavailable",connection);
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
        draw->PathArcTo(at,r, -1.0f,4.14f,24); draw->PathStroke(color,0,2*s);
        draw->AddLine({at.x,at.y-r*1.4f},{at.x,at.y},color,2*s);
    }
}
}


void Open() { model.Open(); animation = 0.0f; }
void SetArtwork(const ImTextureRef& texture) { artwork=texture; }
void SetFont(ImFont* font) { centre_font=font; }
Action Navigate(menu::Command command) { return model.Navigate(command); }

Action Draw(bool closing) {
    auto& io=ImGui::GetIO();
    const auto l=ComputeLayout(io.DisplaySize.x,io.DisplaySize.y);
    const float s=l.scale;
    animation=std::clamp(animation+(closing?-1.0f:1.0f)*std::min(io.DeltaTime,.05f)/.18f,0.0f,1.0f);
    const float ease=1.0f-std::pow(1.0f-animation,3.0f);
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
    std::time_t clock=std::time(nullptr); std::tm local{};
#if defined(_WIN32)
    localtime_s(&local,&clock);
#else
    localtime_r(&clock,&local);
#endif
    char time[48]{};std::strftime(time,sizeof(time),"%H:%M",&local);
    ImGui::PushFont(centre_font,23*s);
    draw->AddText({io.DisplaySize.x-42*s-ImGui::CalcTextSize(time).x,28*s},white,time);
    ImGui::PopFont();
    const bool activities=!model.panel || model.page==Page::Resume;
    if(activities) {
        constexpr const char* names[]={"Resume game","Performance","Gameplay cheats","Controller"};
        constexpr const char* notes[]={"Continue your adventure","Frame times and hardware","Available gameplay options","Connection and controls"};
        const float bottom=io.DisplaySize.y-130*s+slide;
        float x=l.left;
        for(int i=0;i<4;++i) {
            const bool selected=(model.page==Page::Resume && model.row==i);
            card_focus[i]+=(static_cast<float>(selected)-card_focus[i])*std::min(1.0f,io.DeltaTime*15.0f);
            const float focus=card_focus[i],w=(232+44*focus)*s,h=(258+82*focus)*s;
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
            ImGui::PopID(); x+=w+13*s;
        }
        ImGui::PushFont(centre_font,13*s);
        char hint[128]{};
        std::snprintf(hint,sizeof(hint),"%s    %s",model.panel?"Down  Control centre":"Up  Activities",menu::NavigationPrompt());
        draw->AddText({l.left,io.DisplaySize.y-109*s+slide},white,hint);
        ImGui::PopFont();
    } else {
        const float w=470*s,h=(model.page==Page::Controller?366:320)*s;
        const float dock_width=6*72*s,dock_left=(io.DisplaySize.x-dock_width)*.5f;
        const float anchor=dock_left+(static_cast<int>(model.page)+.5f)*72*s;
        const float x=std::clamp(anchor-w*.5f,l.left,l.left+l.width-w);
        const float y=l.dock_y-28*s-h+slide;
        const ImVec2 a{x,y},b{x+w,y+h};
        draw->AddRectFilled({a.x-2*s,a.y+6*s},{b.x+2*s,b.y+6*s},IM_COL32(0,0,0,55),13*s);
        draw->AddRectFilled(a,b,IM_COL32(22,25,31,244),12*s);
        ImGui::PushFont(centre_font,18*s);draw->AddText({x+22*s,y+20*s},muted,titles[static_cast<int>(model.page)]);ImGui::PopFont();
        const char* labels[4]{};const char* values[4]{};char numbers[4][32]{};int rows=0;
        if(model.page==Page::Controller) {
            ImGui::PushFont(centre_font,12*s);draw->AddText({x+22*s,y+51*s},muted,ControllerStatus());ImGui::PopFont();
            labels[0]="Speaker volume";labels[1]="Vibration";labels[2]="Adaptive triggers";labels[3]="Mouse sensitivity";rows=4;
            for(int i=0;i<3;++i) {std::snprintf(numbers[i],sizeof(numbers[i]),"%.0f%%",Libs::Controller::GetSettingScale(static_cast<Libs::Controller::Setting>(i))*100);values[i]=numbers[i];}
            std::snprintf(numbers[3],sizeof(numbers[3]),"%.1fx",Libs::Graphics::HostInputMouseSensitivity());values[3]=numbers[3];
        } else if(model.page==Page::Performance) {
            labels[0]="FPS counter";labels[1]="Detailed monitoring";labels[2]="Frame limit";rows=3;
            values[0]=Libs::Graphics::PerformanceOverlayEnabled()?"On":"Off";values[1]="Toggle";
            values[2]=Libs::VideoOut::FrameLimitLabel();if(!values[2])values[2]="Launch controlled";
        } else if(model.page==Page::Display) {labels[0]="Fullscreen / windowed";values[0]="Toggle";rows=1;}
        else {labels[0]="Cancel and resume";labels[1]="Quit game";rows=2;}
        for(int i=0;i<rows;++i) {
            const float top=y+82*s+i*61*s;
            ImGui::SetCursorScreenPos({x+5*s,top});ImGui::PushID(i);
            const bool click=ImGui::InvisibleButton("row",{w-10*s,56*s});
            if(model.row==i || ImGui::IsItemHovered()) {
                draw->AddRectFilled({x+5*s,top},{x+w-5*s,top+56*s},IM_COL32(255,255,255,9),3*s);
                if(model.row==i)draw->AddRect({x+5*s,top},{x+w-5*s,top+56*s},IM_COL32(234,236,244,225),3*s,0,1.5f*s);
            }
            ImGui::PushFont(centre_font,21*s);
            draw->AddText({x+24*s,top+16*s},white,labels[i]);
            ImGui::PopFont();
            if(values[i]) {ImGui::PushFont(centre_font,17*s);draw->AddText({x+w-24*s-ImGui::CalcTextSize(values[i]).x,top+18*s},muted,values[i]);ImGui::PopFont();}
            if(click){model.row=i;action=model.Activate(true);}ImGui::PopID();
        }
        if(model.page==Page::Display || model.page==Page::Power) {
            const char* note=model.page==Page::Power?"Unsaved progress may be lost.":"Resolution, upscaling, lighting and frame generation";
            ImGui::PushFont(centre_font,13*s);draw->AddText({x+22*s,y+h-70*s},muted,note);
            if(model.page==Page::Display)draw->AddText({x+22*s,y+h-46*s},muted,"use launcher settings and require a game restart.");
            ImGui::PopFont();
        }
    }
    // The dock floats directly over the lower vignette, matching the reference layout.
    const float slot=72*s,dock_width=slot*6,dock_left=(io.DisplaySize.x-dock_width)*.5f;
    const float dock_y=l.dock_y+slide;
    for(int i=0;i<6;++i) {
        const float x=dock_left+i*slot;const bool selected=static_cast<int>(model.page)==i;
        ImGui::SetCursorScreenPos({x,dock_y});ImGui::PushID(100+i);
        const bool click=ImGui::InvisibleButton("dock",{slot,60*s});
        if(selected&&!model.panel)draw->AddCircleFilled({x+slot*.5f,dock_y+23*s},24*s,IM_COL32(255,255,255,22));
        Icon(draw,{x+slot*.5f,dock_y+23*s},i,s,selected?white:IM_COL32(160,164,174,190));
        if(selected) {ImGui::PushFont(centre_font,11*s);draw->AddText({x+(slot-ImGui::CalcTextSize(titles[i]).x)*.5f,dock_y+45*s},white,titles[i]);ImGui::PopFont();}
        if(click){model.page=static_cast<Page>(i);model.panel=false;model.row=0;action=model.Navigate(menu::Command::Confirm);}
        ImGui::PopID();
    }
    for(int i=first_vertex;i<draw->VtxBuffer.Size;++i) {
        auto& color=draw->VtxBuffer[i].col;color=(color&0x00ffffffu)|(static_cast<ImU32>((color>>24)*ease)<<24);
    }
    ImGui::EndDisabled();ImGui::End();ImGui::PopFont();ImGui::PopStyleVar(2);
    return action;
}
} // namespace astro::cheats::centre
