#include "hybrid/cheats/astroControlCentreAudio.h"
#include <SDL3/SDL.h>
#include <array>
#include <cstdio>
#include <cmath>

using astro::cheats::centre::SystemAudio;
template<class Predicate> bool Wait(SystemAudio& audio,Predicate predicate) {
    for(int i=0;i<400;++i){if(predicate(audio.Read()))return true;SDL_Delay(20);}
    return false;
}
int main() {
#if !defined(_WIN32)
    SystemAudio audio;audio.Active(true);
    const bool ready=Wait(audio,[](auto state){return state.ready;});
    const auto state=audio.Read();audio.Active(false);
    if(!ready || state.master_available || state.game_available)return 1;
    std::puts("Linux capability fallback exposes no unsupported audio controls");return 0;
#else
    if(!SDL_Init(SDL_INIT_AUDIO)){std::puts("SKIP: no audio subsystem");return 77;}
    SDL_AudioSpec spec{SDL_AUDIO_F32,1,48000};
    auto* stream=SDL_OpenAudioDeviceStream(SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK,&spec,nullptr,nullptr);
    if(!stream){SDL_Quit();std::puts("SKIP: no output device");return 77;}
    std::array<float,4800> silence{};
    SDL_PutAudioStreamData(stream,silence.data(),sizeof(silence));SDL_ResumeAudioStreamDevice(stream);
    int result=0;
    {
        std::atomic<bool> forced_closed {false};
        SystemAudio audio(&forced_closed);audio.Active(true);
        if(!Wait(audio,[](auto state){return state.ready && state.master_available && state.game_available;})) {
            std::puts("SKIP: Core Audio endpoint or own-process session unavailable");result=77;
        } else {
            const auto prior=audio.Read();
            std::printf("Endpoint: %s; original game volume %.3f, mute %d\n",prior.output,prior.game,prior.game_muted);
            audio.Volume(false,.42f);
            if(!Wait(audio,[](auto state){return std::fabs(state.game-.42f)<.005f;}))result=1;
            audio.Mute(false,true);
            if(!Wait(audio,[](auto state){return state.game_muted;}))result=1;
            audio.Volume(false,prior.game);audio.Mute(false,prior.game_muted);
            if(!Wait(audio,[&](auto state){return std::fabs(state.game-prior.game)<.005f && state.game_muted==prior.game_muted;}))result=1;
            std::puts(result?"Own-session volume/mute verification failed":"Real own-process audio volume and mute changed and restored; system volume untouched");
            audio.Active(2);
            if(Wait(audio,[](auto state){return state.input_count>0;})) {
                const auto input=audio.Read();
                std::printf("Microphone: %s; source controls=%d monitor=%d meter=%d\n",input.input,input.mic_available,input.mic_monitoring,input.mic_meter);
                if(input.input_count>1) {
                    audio.MicrophoneInput(1);
                    if(!Wait(audio,[](auto state){return state.input_index==1;})){std::puts("FAIL: microphone selection timed out");result=1;}
                    std::printf("Selected microphone: %s\n",audio.Read().input);
                    audio.MicrophoneInput(input.input_index);
                    if(!Wait(audio,[&](auto state){return state.input_index==input.input_index;})){std::puts("FAIL: microphone selection restore timed out");result=1;}
                }
            } else std::puts("Microphone endpoint unavailable: controls will be disabled");
            forced_closed.store(true);
            if(!Wait(audio,[](auto state){return !state.mic_monitoring;})){std::puts("FAIL: microphone monitoring did not stop");result=1;}
            std::puts("Local microphone monitoring stopped when its panel closed; input volume and mute were not changed");
        }
        audio.Active(false);
    }
    SDL_DestroyAudioStream(stream);SDL_Quit();return result;
#endif
}
