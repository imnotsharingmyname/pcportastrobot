// Controller-first control centre. Pure navigation/layout is shared by the runtime and tests.
#pragma once
#include "astro_cheat_menu_logic.h"

namespace astro::cheats::centre {
enum class Page { Resume, Controller, Performance, Cheats, Display, Power, Count };
enum class Action { None, Close, Cheats, Speaker, Vibration, Triggers, MouseSensitivity, Fps, Details, FrameLimit, Fullscreen, Quit };
struct Model {
    Page page = Page::Resume;
    bool panel = false;
    int row = 0;
    void Open() { page = Page::Resume; panel = false; row = 0; }
    int Rows() const { return page == Page::Controller ? 4 : page == Page::Performance ? 3 : page == Page::Power ? 2 : 1; }
    Action Activate(bool confirm) {
        switch (page) {
        case Page::Resume: return Action::Close;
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
        if (!panel) {
            if (command == Command::Left || command == Command::Right) {
                const int count = static_cast<int>(Page::Count);
                page = static_cast<Page>((static_cast<int>(page) + (command == Command::Left ? -1 : 1) + count) % count);
                row = 0;
            } else if (command == Command::Up || command == Command::Confirm) {
                if (page == Page::Resume || page == Page::Cheats) return Activate(true);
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
    const float content = std::min(width - 48.0f * scale, 840.0f * scale);
    const float dock = height - 112.0f * scale;
    return {scale, content, (width - content) * 0.5f, dock, dock - 380.0f * scale, 350.0f * scale};
}

// Render thread only. The existing overlay owns the ImGui/Vulkan context and event queue.
void Open();
Action Navigate(menu::Command command);
Action Draw(bool closing = false);
} // namespace astro::cheats::centre
