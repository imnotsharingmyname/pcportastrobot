#include "hybrid/cheats/astroControlCentre.h"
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
const auto session_start = std::chrono::steady_clock::now();
constexpr const char* titles[] = {"Resume", "Controller", "Performance", "Cheats", "Display", "Power"};
constexpr ImU32 white = IM_COL32(240, 245, 255, 255);
constexpr ImU32 muted = IM_COL32(166, 181, 201, 255);
constexpr ImU32 accent = IM_COL32(91, 210, 255, 255);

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
    if (icon == 0) draw->AddTriangleFilled({at.x-r*.6f,at.y-r},{at.x+r,at.y},{at.x-r*.6f,at.y+r},color);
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
Action Navigate(menu::Command command) { return model.Navigate(command); }

Action Draw(bool closing) {
    auto& io = ImGui::GetIO();
    const auto l = ComputeLayout(io.DisplaySize.x, io.DisplaySize.y);
    const float s = l.scale;
    animation = std::clamp(animation + (closing ? -1.0f : 1.0f)*std::min(io.DeltaTime, .05f)/.18f,0.0f,1.0f);
    const float ease = 1.0f - std::pow(1.0f-animation,3.0f);
    const float slide = (1.0f-ease)*36.0f*s;
    auto* background = ImGui::GetBackgroundDrawList();
    background->AddRectFilledMultiColor({0,0},io.DisplaySize,IM_COL32(2,8,18,35),IM_COL32(2,8,18,35),IM_COL32(2,6,15,220),IM_COL32(2,6,15,220));
    ImGui::SetNextWindowPos({l.left,l.card_y+slide});
    ImGui::SetNextWindowSize({l.width,l.card_height+96*s});
    ImGui::PushStyleVar(ImGuiStyleVar_Alpha,ease);
    ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding,{0,0});
    ImGui::PushStyleVar(ImGuiStyleVar_WindowBorderSize,0);
    ImGui::PushFont(nullptr,18*s);
    constexpr auto flags = ImGuiWindowFlags_NoDecoration|ImGuiWindowFlags_NoBackground|ImGuiWindowFlags_NoSavedSettings|ImGuiWindowFlags_NoMove|ImGuiWindowFlags_NoNav;
    ImGui::Begin("##astro_control_centre",nullptr,flags);
    ImGui::BeginDisabled(closing);
    auto* draw = ImGui::GetWindowDrawList();
    const int first_vertex = draw->VtxBuffer.Size;
    const ImVec2 origin = ImGui::GetWindowPos();
    const float card_w = std::min(580.0f*s,l.width);
    const ImVec2 card{origin.x+(l.width-card_w)*.5f,origin.y};
    draw->AddRectFilled({card.x-3*s,card.y+7*s},{card.x+card_w+3*s,card.y+l.card_height+7*s},IM_COL32(0,0,0,55),20*s);
    draw->AddRectFilled(card,{card.x+card_w,card.y+l.card_height},IM_COL32(15,23,35,235),18*s);
    draw->AddRect(card,{card.x+card_w,card.y+l.card_height},IM_COL32(130,176,209,50),18*s);
    draw->AddText({card.x+28*s,card.y+22*s},accent,"ASTROHYBRID");
    std::time_t clock = std::time(nullptr); std::tm local{};
#if defined(_WIN32)
    localtime_s(&local,&clock);
#else
    localtime_r(&clock,&local);
#endif
    char time[48]{}; std::strftime(time,sizeof(time),"%a  %H:%M",&local);
    draw->AddText({card.x+card_w-28*s-ImGui::CalcTextSize(time).x,card.y+22*s},muted,time);
    ImGui::PushFont(nullptr,28*s);
    draw->AddText({card.x+28*s,card.y+64*s},white,titles[static_cast<int>(model.page)]);
    ImGui::PopFont();
    Action action = Action::None;
    const char* labels[4]{}; const char* values[4]{}; char numbers[4][32]{};
    int rows = 0;
    if (model.page == Page::Resume) {
        const auto minutes = std::chrono::duration_cast<std::chrono::minutes>(std::chrono::steady_clock::now()-session_start).count();
        std::snprintf(numbers[0],sizeof(numbers[0]),"Session  %lldh %02lldm",static_cast<long long>(minutes/60),static_cast<long long>(minutes%60));
        draw->AddText({card.x+28*s,card.y+125*s},muted,numbers[0]);
        draw->AddText({card.x+28*s,card.y+175*s},white,"Your adventure is waiting.");
        labels[0]="Resume game"; rows=1;
    } else if (model.page == Page::Controller) {
        ImGui::PushFont(nullptr,12*s);
        draw->AddText({card.x+28*s,card.y+100*s},muted,ControllerStatus());
        ImGui::PopFont();
        labels[0]="Speaker volume"; labels[1]="Vibration"; labels[2]="Adaptive triggers"; labels[3]="Mouse sensitivity"; rows=4;
        for (int i=0;i<3;++i) { std::snprintf(numbers[i],sizeof(numbers[i]),"%.0f%%",Libs::Controller::GetSettingScale(static_cast<Libs::Controller::Setting>(i))*100); values[i]=numbers[i]; }
        std::snprintf(numbers[3],sizeof(numbers[3]),"%.1fx",Libs::Graphics::HostInputMouseSensitivity()); values[3]=numbers[3];
    } else if (model.page == Page::Performance) {
        labels[0]="FPS counter"; labels[1]="Detailed monitoring"; labels[2]="Frame limit"; rows=3;
        values[0]=Libs::Graphics::PerformanceOverlayEnabled()?"On":"Off";
        values[1]="Toggle";
        values[2]=Libs::VideoOut::FrameLimitLabel(); if(!values[2]) values[2]="Launch controlled";
    } else if (model.page == Page::Display) {
        labels[0]="Toggle fullscreen / windowed"; rows=1;
        draw->AddText({card.x+28*s,card.y+220*s},muted,"Resolution, upscaling, frame generation and lighting");
        draw->AddText({card.x+28*s,card.y+249*s},muted,"use launcher settings and require a game restart.");
    } else if (model.page == Page::Cheats) {
        labels[0]="Open gameplay cheats"; rows=1;
        draw->AddText({card.x+28*s,card.y+220*s},muted,"Only cheats verified for the running game are enabled.");
    } else {
        labels[0]="Cancel and resume"; labels[1]="Quit game"; rows=2;
        draw->AddText({card.x+28*s,card.y+220*s},muted,"Quit AstroHybrid? Unsaved progress may be lost.");
    }
    for(int i=0;i<rows;++i) {
        // Keep the home description visible above its single action.
        const float y = card.y+(model.page==Page::Resume?255.0f:120.0f)*s+i*58*s;
        ImGui::SetCursorScreenPos({card.x+18*s,y});
        ImGui::PushID(i);
        const bool pressed = ImGui::InvisibleButton("row",{card_w-36*s,50*s});
        const bool focus = model.panel && model.row==i;
        if(focus || ImGui::IsItemHovered()) {
            draw->AddRectFilled({card.x+18*s,y},{card.x+card_w-18*s,y+50*s},IM_COL32(100,164,202,40),9*s);
            if(focus) draw->AddRect({card.x+18*s,y},{card.x+card_w-18*s,y+50*s},accent,9*s);
        }
        draw->AddText({card.x+30*s,y+14*s},white,labels[i]);
        if(values[i]) draw->AddText({card.x+card_w-32*s-ImGui::CalcTextSize(values[i]).x,y+14*s},accent,values[i]);
        if(pressed) { model.panel=true; model.row=i; action=model.Activate(true); }
        ImGui::PopID();
    }
    const float dock_y=origin.y+l.card_height+20*s;
    draw->AddRectFilled({origin.x,dock_y},{origin.x+l.width,dock_y+70*s},IM_COL32(10,17,29,230),20*s);
    const float slot=l.width/static_cast<int>(Page::Count);
    for(int i=0;i<static_cast<int>(Page::Count);++i) {
        const float x=origin.x+slot*i;
        ImGui::SetCursorScreenPos({x,dock_y}); ImGui::PushID(100+i);
        const bool click=ImGui::InvisibleButton("dock",{slot,70*s});
        const bool selected=static_cast<int>(model.page)==i;
        if(selected) draw->AddRectFilled({x+8*s,dock_y+6*s},{x+slot-8*s,dock_y+64*s},IM_COL32(92,172,216,45),14*s);
        Icon(draw,{x+slot*.5f,dock_y+25*s},i,s,selected?accent:muted);
        ImGui::PushFont(nullptr,13*s);
        draw->AddText({x+(slot-ImGui::CalcTextSize(titles[i]).x)*.5f,dock_y+47*s},selected?white:muted,titles[i]);
        ImGui::PopFont();
        if(click) { model.page=static_cast<Page>(i);model.panel=false;model.row=0; action=model.Navigate(menu::Command::Confirm); }
        ImGui::PopID();
    }
    for (int i=first_vertex;i<draw->VtxBuffer.Size;++i) {
        auto& color=draw->VtxBuffer[i].col;
        color=(color & 0x00ffffffu) | (static_cast<ImU32>((color>>24)*ease)<<24);
    }
    ImGui::EndDisabled(); ImGui::End(); ImGui::PopFont(); ImGui::PopStyleVar(3);
    return action;
}
} // namespace astro::cheats::centre
