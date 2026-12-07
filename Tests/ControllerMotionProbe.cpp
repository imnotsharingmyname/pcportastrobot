#include <SDL3/SDL.h>
#include <cstdio>
#include <cmath>
#include <algorithm>
#include <initializer_list>

int main() {
    SDL_SetHint(SDL_HINT_JOYSTICK_HIDAPI,"1");
    SDL_SetHint(SDL_HINT_JOYSTICK_HIDAPI_PS5,"1");
    SDL_SetHint(SDL_HINT_JOYSTICK_ENHANCED_REPORTS,"1");
    if(!SDL_Init(SDL_INIT_GAMEPAD|SDL_INIT_SENSOR)) {std::printf("SDL error: %s\n",SDL_GetError());return 1;}
    int count=0;auto* ids=SDL_GetGamepads(&count);
    std::printf("Detected %d controllers\n",count);
    for(int i=0;i<count;++i) {
        auto* pad=SDL_OpenGamepad(ids[i]);if(!pad)continue;
        std::printf("id=%u name=%s type=%s vendor=%04x product=%04x connection=%d path=%s\n",ids[i],SDL_GetGamepadName(pad),SDL_GetGamepadStringForType(SDL_GetGamepadType(pad)),SDL_GetGamepadVendor(pad),SDL_GetGamepadProduct(pad),static_cast<int>(SDL_GetGamepadConnectionState(pad)),SDL_GetGamepadPath(pad));
        for(auto sensor:{SDL_SENSOR_GYRO,SDL_SENSOR_ACCEL}) {
            const bool has=SDL_GamepadHasSensor(pad,sensor);
            const bool enabled=has&&SDL_SetGamepadSensorEnabled(pad,sensor,true);
            std::printf("sensor=%d supported=%d enabled=%d rate=%.1f error=%s\n",static_cast<int>(sensor),has,enabled,SDL_GetGamepadSensorDataRate(pad,sensor),enabled?"none":SDL_GetError());
        }
    }
    SDL_free(ids);std::fflush(stdout);
    unsigned gyro=0,accel=0;float peak=0;const auto end=SDL_GetTicks()+20000;
    while(SDL_GetTicks()<end) {
        SDL_Event event{};
        while(SDL_PollEvent(&event)) if(event.type==SDL_EVENT_GAMEPAD_SENSOR_UPDATE) {
            if(event.gsensor.sensor==SDL_SENSOR_GYRO) {++gyro;for(float v:event.gsensor.data)peak=std::max(peak,std::fabs(v));}
            if(event.gsensor.sensor==SDL_SENSOR_ACCEL)++accel;
        }
        SDL_Delay(2);
    }
    std::printf("Sensor reports: gyro=%u accel=%u peak_angular_velocity=%.6f rad/s\n",gyro,accel,peak);
    SDL_Quit();return count>0?0:2;
}
