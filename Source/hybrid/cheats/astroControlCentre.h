// Controller-first control centre. Pure navigation/layout is shared by the runtime and tests.
#pragma once
#include "astro_cheat_menu_logic.h"
struct ImTextureRef;
struct ImFont;

namespace astro::cheats::centre {
enum class Page { Resume, Controller, Performance, Cheats, Display, Power, Count };
enum class Action { None, Close, Cheats, Speaker, Vibration, Triggers, MouseSensitivity, Fps, Details, FrameLimit, Fullscreen, Quit };
struct Model {
    Page page = Page::Resume;
    bool panel = false;
    int row = 0;
    void Open() { page = Page::Resume; panel = false; row = 0; }
    int Rows() const { return page == Page::Controller || page == Page::Resume ? 4 : page == Page::Performance ? 3 : page == Page::Power ? 2 : 1; }
    Action Activate(bool confirm) {
        switch (page) {
        case Page::Resume:
            if (row == 0) return Action::Close;
            if (row == 2) return Action::Cheats;
            page = row == 1 ? Page::Performance : Page::Controller;
            panel = true; row = 0; return Action::None;
        case Page::Cheats: return Action::Cheats;
        case Page::Controller: return row == 0 ? Action::Speaker : row == 1 ? Action::Vibration : row == 2 ? Action::Triggers : Action::MouseSensitivity;
        case Page::Performance: return row == 0 ? Action::Fps : row == 1 ? Action::Details : Action::FrameLimit;
        case Page::Display: return Action::Fullscreen;
        case Page::Power: return confirm ? (row == 0 ? Action::Close : Action::Quit) : Action::None;
        default: return Action::None;
        }
    }
    Action Navigate(menu::Command command) {
        using menu::Command;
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
                const int count = static_cast<int>(Page::Count);
                page = static_cast<Page>((static_cast<int>(page) + (command == Command::Left ? -1 : 1) + count) % count);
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
inline Layout ComputeLayout(float width, float height) {
    const float scale = std::clamp(std::min(width / 1280.0f, height / 720.0f), 0.5f, 3.0f);
    const float content = std::min(width - 80.0f * scale, 1200.0f * scale);
    const float dock = height - 80.0f * scale;
    return {scale, content, (width - content) * 0.5f, dock, height-470.0f*scale, 340.0f * scale};
}

// Render thread only. The existing overlay owns the ImGui/Vulkan context and event queue.
void Open();
Action Navigate(menu::Command command);
Action Draw(bool closing = false);
// Supplied by the existing overlay texture owner; never owns or destroys a GPU resource.
void SetArtwork(const ImTextureRef& texture);
void SetFont(ImFont* font);
} // namespace astro::cheats::centre
