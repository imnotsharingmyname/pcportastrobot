# HDR en AstroHybrid: guía rápida

AstroHybrid muestra el HDR propio del juego (HDR10: PQ, BT.2020), igual que una PS5 conectada a una tele HDR.
No es un HDR inventado a partir de la imagen SDR. El juego hace su tone mapping al brillo real que Windows informa de
tu monitor. Con el HDR apagado, la imagen es exactamente la de siempre.

## 1. Encender el HDR

1. En Windows: **Configuración → Sistema → Pantalla**, elegí el monitor donde jugás y activá **Usar HDR**.
2. En el launcher: **Graphics → HDR → HDR output**:
   - **Automatic (when Windows HDR is on)** (recomendado): HDR solo si Windows tiene el HDR encendido en ese
     monitor. Si no, el juego sale en SDR como siempre.
   - **On**: pide HDR10 aunque Windows no informe HDR (para pantallas que lo informan mal).
   - **Off** (así viene): siempre SDR.
3. Debajo se ve lo que informa tu monitor: brillo pico, brillo a pantalla completa y negro. Si cambiaste algo en
   Windows con el launcher abierto, tocá **Refresh**.

El launcher avisa si el HDR de Windows está apagado o si Auto HDR de Windows está activo para el juego.

## 2. Evitar el "doble HDR": RTX HDR y Auto HDR

El juego ya entrega HDR. Si encima actúa otro HDR, la imagen queda lavada o pasada de brillo.

- **RTX HDR (NVIDIA)**: en la **NVIDIA app → Gráficos → Configuración de programas**, buscá
  `AstroBot-*.exe` (o la configuración global) y dejá **RTX HDR** apagado. Lo mismo para el filtro RTX HDR del
  overlay de NVIDIA (Alt+Z).
- **Auto HDR de Windows**: en **Configuración → Sistema → Pantalla → Gráficos** (o **HDR**), apagá **Auto HDR**,
  por lo menos para los ejecutables del juego.

## 3. Calibrar un OLED

1. Instalá y corré **Windows HDR Calibration** (Microsoft Store), con el monitor en el modo HDR que vas a usar.
   En los QD-OLED, por ejemplo, *HDR True Black 400* informa ~400 nits y *Peak 1000* informa más. Así Windows
   conoce el brillo real del panel, y el launcher lo toma como valor por defecto.
2. En el launcher tocá **Calibrate HDR...**. Se abre una pantalla de calibración al estilo PS5 en el monitor
   principal, en tres pasos:
   - **Pico**: subí con → hasta que el símbolo del centro *apenas* desaparezca dentro del cuadrado blanco, y
     presioná Enter. En ese punto el panel ya no puede mostrar más brillo.
   - **Pantalla completa**: lo mismo, con el blanco ocupando toda la pantalla.
   - **Paper white**: el brillo de los tonos medios, menús y HUD (ver abajo).

   Teclas: ←/→ cambian 10 nits (con Shift, 100), Enter pasa al paso siguiente o guarda, Retroceso vuelve, Esc
   cancela.
3. **Use display values** vuelve a los valores que informa el monitor.

Valores recomendados para OLED:

| Ajuste | Valor |
| --- | --- |
| Black level | **0 nits** (negro real del OLED; el launcher lo pone solo) |
| Peak brightness | el que informa el monitor o el de la calibración (no lo subas por encima del real: se pierden detalles en las luces) |
| Full-screen brightness | el de la calibración; en OLED suele ser bastante menor que el pico |
| Paper white | **200 nits** para un cuarto normal, menos (120–160) a oscuras, **300** = brillo propio del juego (como en PS5) |

## 4. Qué hace el paper white

Astro Bot muestra su blanco "de papel" (el blanco de la versión SDR) a ~300 nits. Con paper white en 300 ves el
juego tal cual lo hace la PS5. Con un valor menor, AstroHybrid baja las sombras y los tonos medios en la misma
proporción, sin tocar el negro ni el pico: con 200 los tonos medios quedan como en SDR a 200 nits, y las luces
siguen llegando al pico. El HUD del juego, el overlay de rendimiento (F2) y las notificaciones de trofeos también
usan el paper white.

Algunas luces chicas del juego (las estrellas del mapa del mundo) pasan el pico que se le informa. Desde el 95 % del
pico, AstroHybrid las comprime suavemente para que entren en el pico sin recortarse ni cambiar de color.

## 5. Si algo no anda

- **Se ve gris o lavado**: revisá que RTX HDR y Auto HDR estén apagados, y que el HDR de Windows esté encendido en
  *ese* monitor.
- **Se ve oscuro**: subí el paper white (300 = brillo del juego) o revisá que el monitor no esté en un modo HDR
  limitado.
- **Las luces se ven "cortadas"**: el pico está por encima de lo que da el panel. Bajalo o recalibrá.
- **Sale en SDR con Automatic**: Windows tiene el HDR apagado en ese monitor, o el juego abrió en otro monitor.
  Mirá la línea `HDR:` del log del juego.
