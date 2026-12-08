// Controller-first control centre. Pure navigation/layout is shared by the runtime and tests.
#pragma once
#include "astro_cheat_menu_logic.h"
struct ImTextureRef;
struct ImFont;

namespace astro::cheats::centre {
enum class Page { Resume, Controller, Performance, Cheats, Display, Preferences, Power, Sound, Microphone, Count };
inline constexpr int kPages=static_cast<int>(Page::Count);
enum class Action { None, Close, Cheats, Speaker, Vibration, Triggers, MouseSensitivity, Fps, Details, FrameLimit, Fullscreen, Quit, MasterVolume, GameVolume, MasterMute, GameMute, MicrophoneInput, MicrophoneVolume, MicrophoneMute, PhysicsStep };
struct Model {
    Page page = Page::Resume;
    bool panel = false;
    int row = 0;
    bool customizing = false;
    bool custom_from_preferences=false;
    std::array<Page,kPages> order {Page::Resume,Page::Controller,Page::Performance,Page::Cheats,Page::Display,Page::Sound,Page::Microphone,Page::Preferences,Page::Power};
    unsigned hidden = 0;
    int scale = 100;
    bool reduced_motion = false;
    bool sounds = true;
    bool audio_master=false,audio_game=false;
    bool microphone=false,microphone_input=false;
    bool physics_available=false;
    bool speaker_available=false,rumble_available=false,triggers_available=false;
    int Position() const { for (int i=0;i<kPages;++i) if (order[i]==page) return i; return 0; }
    bool Visible(Page p) const {
#if !defined(_WIN32)
        if(p==Page::Sound || p==Page::Microphone)return false; // No Linux system-audio backend is connected yet.
#endif
        return customizing || (hidden & (1u<<static_cast<unsigned>(p)))==0;
    }
    void Step(int direction) {
        int i=Position();
        for(int tries=0;tries<kPages;++tries) {i=(i+direction+kPages)%kPages;if(Visible(order[i])){page=order[i];return;}}
    }
    void Open() { page = Page::Resume; panel = false; row = 0; customizing = false; custom_from_preferences=false; }
    int Rows() const { return page == Page::Controller || page == Page::Resume || page == Page::Preferences || page == Page::Sound || page == Page::Performance ? 4 : page == Page::Microphone ? 3 : page == Page::Power ? 2 : 1; }
    Action Activate(bool confirm) {
        switch (page) {
        case Page::Resume:
            if (row == 0) return Action::Close;
            if (row == 2) return Action::Cheats;
            page = row == 1 ? Page::Performance : Page::Controller;
            panel = true; row = 0; return Action::None;
        case Page::Cheats: return Action::Cheats;
        case Page::Controller: return row == 0 ? (speaker_available?Action::Speaker:Action::None) : row == 1 ? (rumble_available?Action::Vibration:Action::None) : row == 2 ? (triggers_available?Action::Triggers:Action::None) : Action::MouseSensitivity;
        case Page::Performance: return row == 0 ? Action::Fps : row == 1 ? Action::Details : row == 2 ? Action::FrameLimit : physics_available ? Action::PhysicsStep : Action::None;
        case Page::Display: return Action::Fullscreen;
        case Page::Sound:
            return row==0?(audio_master?Action::MasterVolume:Action::None):row==1?(audio_game?Action::GameVolume:Action::None):row==2?(audio_master?Action::MasterMute:Action::None):(audio_game?Action::GameMute:Action::None);
        case Page::Microphone:
            return row==0?(microphone_input?Action::MicrophoneInput:Action::None):row==1?(microphone?Action::MicrophoneVolume:Action::None):(microphone?Action::MicrophoneMute:Action::None);
        case Page::Preferences:
            if(row==0) scale=scale>=125?85:scale+5;
            if(row==1) reduced_motion=!reduced_motion;
            if(row==2) sounds=!sounds;
            if(row==3) {customizing=true;custom_from_preferences=true;panel=false;}
            return Action::None;
        case Page::Power: return confirm ? (row == 0 ? Action::Close : Action::Quit) : Action::None;
        default: return Action::None;
        }
    }
    Action Navigate(menu::Command command) {
        using menu::Command;
        if(command==Command::Options) {
            if(customizing) {
                customizing=false;
                if(custom_from_preferences){page=Page::Preferences;panel=true;row=3;}
            } else if(!panel) {customizing=true;custom_from_preferences=false;}
            return Action::None;
        }
        if(customizing) {
            if(command==Command::Close) {customizing=false;if(custom_from_preferences){page=Page::Preferences;panel=true;row=3;}}
            if(command==Command::Up) Step(-1);
            if(command==Command::Down) Step(1);
            if(command==Command::Left || command==Command::Right) {
                const int at=Position(),next=(at+(command==Command::Left?-1:1)+kPages)%kPages;
                std::swap(order[at],order[next]);
            }
            if(command==Command::Confirm && page!=Page::Resume && page!=Page::Power && page!=Page::Preferences)
                hidden^=1u<<static_cast<unsigned>(page);
            return Action::None;
        }
        if (command == Command::Close) {
            if (panel) { panel = false; row = 0; return Action::None; }
            return Action::Close;
        }
        if (panel && page == Page::Resume) {
            if (command == Command::Left) row = (row+3)%4;
            if (command == Command::Right) row = (row+1)%4;
            if (command == Command::Down) panel = false;
            if (command == Command::Confirm) return Activate(true);
            return Action::None;
        }
        if (!panel) {
            if (command == Command::Left || command == Command::Right) {
                Step(command == Command::Left ? -1 : 1);
                row = 0;
            } else if (command == Command::Up || command == Command::Confirm) {
                if (page == Page::Cheats || (page == Page::Resume && command == Command::Confirm)) return Activate(true);
                panel = true;
                row = 0; // Quit always starts on Cancel.
            }
            return Action::None;
        }
        if (command == Command::Up) row = (row + Rows() - 1) % Rows();
        if (command == Command::Down) row = (row + 1) % Rows();
        if (command == Command::Left || command == Command::Right || command == Command::Confirm)
            return Activate(command == Command::Confirm);
        return Action::None;
    }
};

struct Layout { float scale, width, left, dock_y, card_y, card_height; };
// Keep the focused activity visible when accessibility scaling makes the strip wider than the screen.
// The strip deliberately continues beyond the safe area, like a horizontal console carousel.
inline float ActivityScrollTarget(float viewport, float scale, const std::array<float,4>& focus, int selected) {
    if (selected < 0 || selected >= 4 || viewport <= 0.0f || scale <= 0.0f) return 0.0f;
    float cursor=0.0f,left=0.0f,right=0.0f;
    for(int i=0;i<4;++i) {
        const float width=(240.0f+54.0f*std::clamp(focus[i],0.0f,1.0f))*scale;
        if(i==selected){left=cursor;right=cursor+width;}
        cursor+=width+(i<3?10.0f*scale:0.0f);
    }
    return std::clamp(right-viewport,0.0f,std::max(0.0f,std::min(left,cursor-viewport)));
}
inline Layout ComputeLayout(float width, float height) {
    const float scale = std::clamp(std::min(width / 1280.0f, height / 720.0f), 0.5f, 3.0f);
    const float content = std::min(width - 106.6667f * scale, 1200.0f * scale);
    const float dock = height - 72.0f * scale;
    return {scale, content, (width - content) * 0.5f, dock, height-470.0f*scale, 340.0f * scale};
}

// Render thread only. The existing overlay owns the ImGui/Vulkan context and event queue.
void Open();
Action Navigate(menu::Command command);
Action Draw(bool closing = false);
// Supplied by the existing overlay texture owner; never owns or destroys a GPU resource.
void SetArtwork(const ImTextureRef& texture);
void SetFont(ImFont* font);
void DeactivateAudio();
} // namespace astro::cheats::centre
