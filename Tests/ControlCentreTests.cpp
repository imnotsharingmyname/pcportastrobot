#include "astroControlCentre.h"
#include <cstdio>
#include <cstdlib>

using namespace astro::cheats;
void Require(bool value, const char* text) {
    if (!value) { std::fprintf(stderr,"Control centre: %s\n",text); std::exit(1); }
}
int main() {
    centre::Model m;
    m.Open();
    Require(m.Navigate(menu::Command::Confirm)==centre::Action::Close,"resume did not close");
    m.Navigate(menu::Command::Left);
    Require(m.page==centre::Page::Power,"dock wrapping failed");
    Require(m.Navigate(menu::Command::Confirm)==centre::Action::None,"first press quit without confirmation");
    Require(m.row==0 && m.panel,"quit did not default to cancel");
    Require(m.Navigate(menu::Command::Right)==centre::Action::None,"direction confirmed quit");
    m.Navigate(menu::Command::Down);
    Require(m.Navigate(menu::Command::Left)==centre::Action::None,"direction confirmed selected quit");
    Require(m.Navigate(menu::Command::Confirm)==centre::Action::Quit,"explicit quit confirmation failed");
    Require(m.Navigate(menu::Command::Close)==centre::Action::None && !m.panel,"back did not return to dock");
    m.Open(); m.Navigate(menu::Command::Right); m.Navigate(menu::Command::Confirm);
    Require(m.Navigate(menu::Command::Confirm)==centre::Action::None,"unsupported controller speaker was actionable");
    m.speaker_available=m.rumble_available=m.triggers_available=true;
    Require(m.Navigate(menu::Command::Right)==centre::Action::Speaker,"speaker not routed");
    m.Navigate(menu::Command::Down);
    Require(m.Navigate(menu::Command::Confirm)==centre::Action::Vibration,"vibration not routed");
    m.Navigate(menu::Command::Down);
    Require(m.Navigate(menu::Command::Left)==centre::Action::Triggers,"triggers not routed");
    m.Navigate(menu::Command::Down);
    Require(m.Navigate(menu::Command::Confirm)==centre::Action::MouseSensitivity,"live mouse sensitivity not routed");
    m.Navigate(menu::Command::Close); m.Navigate(menu::Command::Right); m.Navigate(menu::Command::Confirm);
    Require(m.Navigate(menu::Command::Confirm)==centre::Action::Fps,"FPS not routed");
    m.Navigate(menu::Command::Down);
    Require(m.Navigate(menu::Command::Right)==centre::Action::Details,"monitoring not routed");
    m.Navigate(menu::Command::Down);
    Require(m.Navigate(menu::Command::Right)==centre::Action::FrameLimit,"frame cap not routed");
    m.Open(); m.Navigate(menu::Command::Up); m.Navigate(menu::Command::Right);
    Require(m.row==1 && m.panel,"activity cards are not navigable");
    m.Navigate(menu::Command::Confirm);
    Require(m.page==centre::Page::Performance && m.panel,"activity card did not open its real control panel");
    centre::Model custom;
    custom.page=centre::Page::Preferences;custom.panel=true;custom.row=3;
    custom.Navigate(menu::Command::Confirm);
    Require(custom.customizing && !custom.panel,"customization did not open");
    const int before=custom.Position();custom.Navigate(menu::Command::Left);
    Require(custom.Position()==(before+centre::kPages-1)%centre::kPages,"control bar did not reorder the selected icon");
    custom.page=centre::Page::Controller;custom.Navigate(menu::Command::Confirm);
    Require((custom.hidden&(1u<<static_cast<unsigned>(centre::Page::Controller)))!=0,"optional icon did not hide");
    custom.page=centre::Page::Resume;custom.Navigate(menu::Command::Confirm);
    Require((custom.hidden&1u)==0,"mandatory Home icon was hidden");
    custom.Navigate(menu::Command::Close);
    Require(!custom.customizing && custom.panel && custom.page==centre::Page::Preferences,"customization did not return to preferences");
    custom.Open();custom.Navigate(menu::Command::Right);
    Require(custom.page!=centre::Page::Controller,"normal navigation selected a hidden icon");
    custom.page=centre::Page::Preferences;custom.panel=true;custom.row=0;
    for(int i=0;i<30;++i){custom.Navigate(menu::Command::Confirm);Require(custom.scale>=85&&custom.scale<=125,"interface scale escaped bounds");}
    custom.row=1;const bool old_motion=custom.reduced_motion;custom.Navigate(menu::Command::Confirm);
    Require(custom.reduced_motion!=old_motion,"reduced animations did not toggle");
    centre::Model dock;
    dock.Navigate(menu::Command::Options);
    Require(dock.customizing,"Options did not open dock customization");
    dock.Navigate(menu::Command::Options);
    Require(!dock.customizing && !dock.panel,"Options did not return to dock");
    for (const auto size : {std::array<float,2>{1280,720}, {1920,1080}, {2560,1440}, {3840,2160}, {3440,1440}, {5120,1440}, {640,360}}) {
        const auto l=centre::ComputeLayout(size[0],size[1]);
        Require(l.left>=0 && l.left+l.width<=size[0],"horizontal layout outside display");
        Require(l.card_y>=0 && l.card_y+l.card_height+96*l.scale<=size[1],"vertical layout outside display");
        Require(l.width/6>75*l.scale,"dock labels overlap");
        for(const int percent:{85,100,125})for(int selected=0;selected<4;++selected) {
            std::array<float,4> focus{};focus[selected]=1.0f;
            const float scale=l.scale*percent/100.0f;
            const float offset=centre::ActivityScrollTarget(l.width,scale,focus,selected);
            float left=0.0f;
            for(int i=0;i<selected;++i)left+=(240.0f+54.0f*focus[i]+10.0f)*scale;
            const float right=left+(240.0f+54.0f*focus[selected])*scale;
            Require(left-offset>=-.01f && right-offset<=l.width+.01f,"scaled activity focus outside safe area");
        }
    }
    Require(centre::ActivityScrollTarget(0,1,{1,0,0,0},0)==0,"empty activity viewport invalid");
    menu::Lifecycle life;
    life.Open(); life.RequestClose();
    Require(!life.Step(true,0.0),"held confirmation leaked into game");
    Require(life.Step(false,0.2) && !life.Captures(),"input not restored on release");
    life.Open(); Require(life.ForceClose() && !life.Captures(),"focus loss did not restore input");
    std::puts("Control centre navigation, quit confirmation, input lifecycle and seven display sizes passed");
}
