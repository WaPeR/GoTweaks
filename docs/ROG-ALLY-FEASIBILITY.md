# Viabilidad: convertir el widget de Legion en un widget exclusivo para ASUS ROG Ally

- **Repositorio:** `WaPeR/GoTweaks` (fork de `corando98/GoTweaks`)
- **Fecha:** 2026-12-12
- **Pregunta:** ¿se puede convertir el widget específico de Lenovo Legion en uno exclusivo para ASUS ROG Ally?

## Respuesta corta

**Sí, es viable**, y la arquitectura del proyecto ya está preparada para ello: `DeviceType` reserva `ROGAlly = 30` y `DeviceRegistry` tiene la línea `// new ROGAllyConfig()` comentada.

Pero conviene separar dos cosas:

1. **Añadir detección + TDP genérico del Ally**: relativamente sencillo (días de trabajo).
2. **Alcanzar paridad de funciones con la versión Legion** (curvas de ventilador, RGB, remapeo de botones ASUS, giroscopio, límite de batería): requiere una capa nueva específica de ASUS y **pruebas en hardware real** (semanas, no horas).

No es un simple “cambiar el nombre del dispositivo”: el 90 % del código específico de Legion habla WMI/HID de Lenovo y no sirve para ASUS.

---

## 1. Qué ya se puede reutilizar

La abstracción de dispositivos es agnóstica y eso ayuda mucho:

| Componente | Reutilizable | Notas |
|------------|--------------|-------|
| `DeviceConfig` / `DeviceRegistry` / `DeviceDetector` | ✅ | Solo hace falta una `ROGAllyConfig` y registrar IDs de modelo. |
| Detección por WMI (`Win32_ComputerSystemProduct` + `Win32_ComputerSystem`) | ✅ | ASUS expone `Vendor = "ASUSTeK COMPUTER INC."` y `SystemFamily = "ROG Ally"` (verificar en cada SKU). |
| Ruta de TDP genérica (PawnIO / Ryzen SMU / RyzenAdj) | ✅ parcial | Puede dar TDP sin tocar firmware ASUS, pero sin modos ni curvas oficiales. |
| Emulación de mando (ViGEm/VIIPER), OSD RTSS, perfiles, auto-TDP | ✅ | Todo el “esqueleto” sirve. |
| Giroscopio / sensores | ✅ parcial | El pipeline existe; hay que aportar la fuente de datos del IMU del Ally. |
| Curvas de ventilador, RGB, botones ASUS | ❌ | Hoy son 100 % Lenovo (`LenovoWMIService`, `LegionControllerService`, HID Legion). |

---

## 2. Qué es específico de Legion (y no se puede reutilizar)

- `Devices/Libraries/Legion/LenovoWMIService.cs` → WMI `LENOVO_GAMEZONE_DATA`, `LENOVO_OTHER_METHOD`, `LENOVO_FAN_METHOD`.
- `LegionManager` y sus parciales → lógica de EC, curvas, botones Legion, `LegionControllerService`.
- `LegionGo2EcAccess.cs` y acceso EC directo.
- Protocolo HID propietario de los mandos Legion (incluidos Go S y Go 2).
- Nombres de modos y límites concretos de Lenovo.

Nada de esto funciona en un ROG Ally.

---

## 3. Equivalentes en ASUS ROG Ally

Existen dos vías de acceso, ambas usadas por proyectos abiertos de referencia (G-Helper y HandheldCompanion):

### 3.1. Vía IOCTL `ATKACPI` (la que usa G-Helper)

- Dispositivo: `\\.\ATKACPI`
- `DeviceIoControl` con código `0x0022240C`
- Comandos: `DSTS = 0x53545344` (leer), `DEVS = 0x53564544` (escribir), `INIT = 0x54494E49`.

### 3.2. Vía WMI `root\wmi` → `AsusAtkWmi_WMNB`

- Métodos `DEVS` (set) y `DSTS` (get) con `Device_ID` + `Control_status`.
- Requiere el driver de ASUS System Control Interface instalado.
- En algunos modelos el IOCTL `DEVS` puede colgar el EC para ciertos modos, mientras la ruta WMI es segura; conviene implementar **WMI como principal** y IOCTL como fallback (o al revés, según pruebas en el Ally).

### 3.3. IDs relevantes (Linux `asus-wmi.h` / G-Helper / HandheldCompanion)

**TDP / potencia**

| Función | Device ID |
|---------|-----------|
| SPL / PL1 (sostenido) | `0x001200A3` |
| sPPT / PL2 (boost corto) | `0x001200A0` |
| fPPT / PL3 (boost rápido) | `0x001200C1` |
| Modo de rendimiento (Silent/Performance/Turbo/Manual) | `0x00120075` |
| Límite de carga de batería | `0x00120057` |

Notas de implementación observadas en la comunidad:
- El orden recomendado de escritura es **FPPT → SPPT → SPL**, con pausas de ~100 ms.
- En el DSDT del Ally X, el bit 16 del argumento activa un flag de “modo manual” (`MPMD`); hay que respetarlo para que los límites se apliquen.
- El modo Manual (4) debe fijarse antes de escribir límites personalizados.

**Ventiladores**

| Función | Device ID |
|---------|-----------|
| Curva ventilador CPU | `0x00110024` |
| Curva ventilador GPU | `0x00110025` |
| Curva ventilador central | `0x00110032` |
| Control directo CPU / GPU / Mid | `0x00110013` / `0x00110014` / `0x00110031` |
| Fan boost mode | `0x00110018` |

El ROG Ally tiene **dos ventiladores** (CPU y GPU), no uno como el Legion Go. La curva es un paquete de 8 puntos (temperatura, velocidad) que hay que empaquetar en el formato que espera el EC.

**RGB / Aura**

- HID de ASUS: `VID 0x0B05`, `PID 0x1ABE` / `0x1B4C`.
- ID HID de Aura: `0x5D`; mensajes `0xB4` (apply) y `0xB5` (set).
- Modos: Solid, Breathing, Rainbow, Wheel, Wave; zonas: left/right stick, etc.

**Mando y botones**

- El Ally expone un mando Xbox por HID con el mismo VID/PID.
- Botones extra (Armoury Crate, M1/M2, etc.) llegan por reportes HID propietarios; hay que mapearlos.
- Referencias: `HandheldCompanion/Devices/ASUS/XboxROGAlly.cs`, `ROGAlly.cs`, `g-helper/app/Ally/AllyControl.cs`.

**Giroscopio**

- El Ally tiene IMU; HandheldCompanion incluye matrices de calibración en `Resources/Devices/ROGAlly.json` y `ROGAllyX.json`.

---

## 4. Plan de implementación propuesto

### Fase 0 — Detección (baja dificultad)

1. Añadir `ROGAlly = 30` (y `ROGAllyX = 31` si se quiere separar) a `Shared/Enums/DeviceType.cs`.
2. Crear `Devices/ROGAlly/ROGAllyConfig.cs`:
   - `Manufacturer = "ASUS"`
   - `ModelIds = { "RC71L", "RC72LA", ... }` (verificar cadenas reales de WMI; puede requerir coincidencia por `Contains`/`StartsWith`).
   - `VariantIds` con `"ROG Ally"`.
   - Flags: `SupportsWmiTdp = true`, `SupportsFanControl = true`, `SupportsRgbLighting = true`, `SupportsGyro = true`, `SupportsControllerRemap = true`, `HasTouchpad = false`, `HasDetachableControllers = false`, `HasScrollWheel = false`.
3. Registrar en `DeviceRegistry` antes del `Generic`.
4. Añadir `AsusDeviceDetector` o ampliar `DeviceDetector` para leer también `Win32_ComputerSystem.SystemFamily`.

**Resultado:** el widget reconoce el Ally y muestra u oculta tarjetas según los flags, aunque aún no controle hardware.

### Fase 1 — TDP y modos (dificultad media)

1. Crear `Devices/Libraries/Asus/AsusWmiService.cs`:
   - Abrir `root\wmi` → `AsusAtkWmi_WMNB` (o IOCTL `ATKACPI` como fallback).
   - `SetDeviceStatus(id, value)` / `GetDeviceStatus(id)`.
   - `SetPerformanceMode(mode)`, `SetPptLimits(spl, sppt, fppt)`.
2. Crear `ROGAllyManager` (o reutilizar `PerformanceManager` con un backend ASUS) que:
   - Lea los límites actuales.
   - Aplique SPL/sPPT/fPPT con el orden y pausas correctos.
   - Sincronice el modo (Silent/Performance/Turbo/Manual) con el TDP.
3. Fallback: si ASUS WMI no está disponible, usar la ruta genérica PawnIO/RyzenAdj (ya existe).

**Resultado:** control de TDP y modos funcional, que es el 70 % del valor percibido.

### Fase 2 — Ventiladores (dificultad media-alta)

1. Implementar lectura/escritura de curvas CPU/GPU (`0x00110024` / `0x00110025`).
2. Mapear la UI de curva existente (hoy orientada a Legion) a dos ventiladores.
3. Añadir protecciones: límites mínimos, histéresis, watchdog y restauración de la curva de fábrica al salir.

**Resultado:** control de ventiladores, con riesgo de EC si se escriben valores inválidos → **probar primero en modo lectura**.

### Fase 3 — RGB, botones y extras (dificultad alta)

1. `AsusAuraHidService` para RGB.
2. `AsusControllerService` para botones M1/M2/Armoury Crate y remapeo.
3. Límite de carga de batería (`0x00120057`).
4. Giroscopio: fuente IMU + calibración.

### Fase 4 — Empaquetado y pruebas

- Probar en **ROG Ally Z1 Extreme** y **ROG Ally X** (BIOS distintas).
- Verificar que no se rompe nada en Legion/GPD (regresión).
- Documentar limitaciones y modelos soportados.

---

## 5. Riesgos y consideraciones

| Riesgo | Impacto | Mitigación |
|--------|---------|------------|
| Diferencias de EC/BIOS entre Ally y Ally X | Alto | Probar ambos; usar detección por modelo y rutas separadas. |
| El IOCTL `DEVS` puede colgar el EC en algunos modos | Alto | Preferir WMI; validar rango antes de escribir; watchdog. |
| Escritura de curvas de ventilador incorrecta | Alto | Empezar en solo lectura; límites conservadores; restaurar al salir. |
| Dependencia del driver ASUS System Control Interface | Medio | Detectar ausencia y degradar a TDP genérico. |
| Falta de hardware para pruebas | Alto | No publicar como “soportado” hasta validar en dispositivo real. |
| Anticheat / garantía | Medio | Advertir al usuario; no tocar firmware. |

---

## 6. Conclusión

- **A nivel de arquitectura:** sí, el proyecto está diseñado para añadir `ROGAlly` con una `DeviceConfig`.
- **A nivel de funciones:** no basta con “renombrar” el widget Legion; hay que escribir una capa ASUS nueva (WMI/IOCTL, curvas de dos ventiladores, RGB HID, botones ASUS, IMU).
- **Esfuerzo realista:** TDP + detección en días; paridad completa en varias semanas y con hardware físico.
- **Recomendación:** empezar por Fase 0 + Fase 1 (detección y TDP), publicarlo como “soporte experimental” y añadir el resto por fases con pruebas en Ally y Ally X.

---

## 7. ¿Se puede reutilizar G-Helper (`seerge/g-helper`) como base?

**Sí, pero como fuente para portar/adaptar, no como reemplazo directo.**

### 7.1. Licencia

- G-Helper es **GPL-3.0**.
- GoTweaks tiene código propio **MIT**, pero sus binarios distribuidos ya son **GPL-3.0** porque enlazan `libviiper.dll` (ver `LICENSING.md`).

Por tanto, incorporar código de G-Helper es **compatible con la distribución combinada GPL-3.0** de GoTweaks, siempre que:

1. Se conserven los avisos de copyright/licencia GPL-3.0 en los archivos portados.
2. Se documente en `THIRD-PARTY-NOTICES.md` / `LICENSING.md` que parte del soporte ASUS deriva de G-Helper.
3. Se mantenga disponible el código fuente correspondiente (ya está en el repositorio).

**Matiz importante:** los archivos que contengan código derivado de G-Helper **ya no podrán reutilizarse solo bajo MIT**; quedan bajo GPL-3.0. El resto del código original de GoTweaks puede seguir siendo MIT individualmente.

### 7.2. Diferencia técnica

| | G-Helper | GoTweaks |
|---|---|---|
| Framework | `net10.0-windows` | `net48` |
| UI | WinForms | UWP / Game Bar |
| HID | `HidSharpCore` 1.3.0 | `HidSharp` 2.1.0 |
| Enfoque | App de escritorio | Helper elevado + widget |
| Dependencias | FftSharp, NAudio, NvAPIWrapper, TaskScheduler | ADLX, LibreHardwareMonitor, NLog, etc. |

No es “copiar y pegar”: hay que adaptar APIs, quitar WinForms y ajustar el lenguaje a C# 8.

### 7.3. Qué archivos merece la pena portar

| Archivo de G-Helper | Uso | Adaptación |
|---|---|---|
| `app/AsusACPI.cs` | Capa IOCTL `ATKACPI`: `DEVS`/`DSTS`, modos, PPT (SPL/sPPT/fPPT), curvas de ventilador, límite de batería, temperatura | **Máxima prioridad.** Portar a `Devices/Libraries/Asus/AsusAcpiService.cs`, sustituir `Logger`/`AppConfig` por equivalentes de GoTweaks y eliminar lógica de portátiles. |
| `app/USB/AsusHid.cs` | HID ASUS: Aura RGB e input | Portar a `AsusHidService`; adaptar `HidSharpCore` → `HidSharp` 2.1.0. |
| `app/Fan/FanSensorControl.cs` | Límites mín/máx y calibración de ventiladores | Portar solo constantes y helpers; la UI no. |
| `app/Mode/ModeControl.cs` / `Modes.cs` | Lógica de modos Silent/Performance/Turbo/Manual | Usar como **referencia** para `ROGAllyManager`. |
| `app/Ally/AllyControl.cs` | Mapeo de botones, reportes HID, ejes, modo mando/ratón | Usar como **referencia**; está muy acoplado a G-Helper. Reescribir lo necesario. |

### 7.4. Qué NO portar

- Toda la UI WinForms (`SettingsForm`, `Fans`, `Modes`, etc.).
- `AppConfig`, `Logger`, `Program` y utilidades específicas de G-Helper.
- La capa GPU/NVIDIA (`Gpu/AMD`, `NvAPIWrapper`): GoTweaks ya tiene su propio `AMDManager`/ADLX.
- `FftSharp`, `NAudio`, `TaskScheduler`: no hacen falta para el widget.

### 7.5. Arquitectura recomendada de integración

```
Devices/
  ROGAlly/
    ROGAllyConfig.cs          // detección y feature flags
  Libraries/
    Asus/
      AsusAcpiService.cs      // portado/adaptado de G-Helper
      AsusHidService.cs       // Aura / input HID
      ROGAllyManager.cs       // propiedades: TDP, modos, fan, RGB
```

`ROGAllyManager` debe exponer la misma superficie de propiedades que espera el widget (TDP, modo, fan, etc.) y usar `AsusAcpiService` internamente. Si `ATKACPI` no está disponible, se degrada al TDP genérico (PawnIO/RyzenAdj).

### 7.6. Conclusión sobre G-Helper

- **Licencia:** compatible con la distribución GPL-3.0 actual, con atribución.
- **Código:** buena base para `AsusACPI`, HID y constantes de ventilador; mala base para la UI.
- **Esfuerzo:** portar `AsusACPI` + TDP/modos es abordable; RGB, botones y curvas requieren pruebas en Ally/Ally X.
- **Riesgo:** G-Helper soporta muchos portátiles ASUS; hay que aislar solo las rutas del Ally y validar en hardware real.

---

## 8. Referencias técnicas

- Linux `asus-wmi.h`: IDs de dispositivo y métodos `DEVS`/`DSTS`.
- G-Helper (`seerge/g-helper`): `app/AsusACPI.cs`, `app/Ally/AllyControl.cs`.
- HandheldCompanion (`Valkirie/HandheldCompanion`): `Devices/ASUS/AsusACPI.cs`, `ROGAlly.cs`, `ROGAllyX.cs`, `XboxROGAlly.cs`.
- Documentación de la comunidad sobre el DSDT del Ally X y el bit 16 de modo manual.
