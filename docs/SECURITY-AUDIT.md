# Auditoría de seguridad — GoTweaks

- **Repositorio auditado:** `WaPeR/GoTweaks` (fork de `corando98/GoTweaks`)
- **Rama:** `release/v0.3.98.0`
- **Commit de partida:** `99ed5f5` — _Tab Settings + Setup tab, stability round_
- **Fecha:** 2026-12-12
- **Alcance:** código C#/.NET Framework 4.8 del helper elevado (`XboxGamingBarHelper`), widget UWP (`XboxGamingBar`), proyectos compartidos, scripts de instalación/desinstalación y binarios incluidos.

---

## 1. Resumen ejecutivo

**No se ha encontrado código intencionadamente malicioso**: no hay payloads ofuscados, exfiltración de datos, telemetría oculta, persistencia no documentada ni ejecución remota de comandos arbitrarios por parte del autor.

Sin embargo, **sí existen debilidades de seguridad reales y explotables** en el modelo de privilegios del helper. La más grave es que el helper se ejecuta **elevado** y expone un canal IPC (named pipe) **accesible por cualquier aplicación UWP**, sin validar qué proceso/paquete se conecta. Combinado con comandos que descargan y ejecutan contenido, esto constituye una **primitiva de elevación de privilegios local** si un atacante ya puede ejecutar código en la sesión del usuario.

Estado de las correcciones aplicadas en este fork:

| # | Hallazgo | Severidad | Estado |
|---|----------|-----------|--------|
| 1 | Named pipe elevado accesible por cualquier app UWP, sin validar cliente | **Crítica** | Documentado (requiere rediseño + pruebas en hardware) |
| 2 | `LaunchUrl` ejecutaba cualquier `FileName` con `UseShellExecute` | **Crítica** | **Corregido** |
| 3 | `InstallUpdate` aceptaba rutas locales y URLs arbitrarias | **Alta** | **Corregido** |
| 4 | Bypass de allowlist por sufijo (`evilgithub.com`, `evil-lenovo.com`) | **Alta** | **Corregido** |
| 5 | Helper elevado desplegado en ruta escribible por el usuario | **Alta** | Documentado (requiere cambio de instalación) |
| 6 | Instaladores descargados sin verificar firma Authenticode | **Media** | Documentado |
| 7 | Autoactualización MSIX sin fijar publisher/identidad | **Media** | Documentado |
| 8 | Componentes de acceso a kernel/hardware (`WinRing0x64`, `inpoutx64`, `libryzenadj`) | **Alta (riesgo aceptado)** | Documentado |
| 9 | DLLs empaquetadas sin firma Authenticode | **Informativa** | Documentado |

---

## 2. Metodología

1. Revisión estática de todo el código C# del helper, widget y proyectos compartidos.
2. Búsqueda de patrones de riesgo: `Process.Start`, `WebClient`, `DownloadFile`, `HttpClient`, `StreamReader`/pipes, tareas programadas (`schtasks`), registro, WMI, acceso a EC/SMU.
3. Revisión de los 4 scripts `.ps1` (instalación, desinstalación, empaquetado, utilidades) y de los `.yml` de CI.
4. Comprobación de procedencia y firma de los binarios incluidos (`Get-AuthenticodeSignature`, hashes).
5. Revisión del subsistema de dispositivos (`DeviceConfig`, `DeviceRegistry`, `DeviceDetector`) y de las capas específicas de Lenovo.
6. Compilación de verificación del helper (`dotnet build`, .NET Framework 4.8) para confirmar que los cambios introducidos compilan.

---

## 3. Hallazgos detallados

### H1 — Canal IPC elevado sin autenticación de cliente (CRÍTICO)

**Evidencia:** `XboxGamingBarHelper/IPC/NamedPipeServer.cs`, `CreatePipeWithSecurity()`.

El pipe `\\.\pipe\GoTweaksHelper` se crea con reglas de acceso que conceden `ReadWrite` a:

- `S-1-15-2-1` (`ALL APPLICATION PACKAGES`)
- `S-1-15-2-2` (`ALL RESTRICTED APPLICATION PACKAGES`)

No se valida la identidad del proceso cliente (PID, SID de paquete, familia de paquete ni firma). Cualquier aplicación UWP instalada —incluida una app maliciosa del Store o sideloaded— puede conectarse y enviar mensajes.

**Impacto:** el helper corre con privilegios elevados y expone comandos de administración (TDP, drivers, tareas programadas, hibernación, inyección de teclas, etc.). Esto convierte el pipe en una superficie de ataque de escalada local.

**Recomendación:**
- Reducir la ACL al SID del paquete concreto de GoTweaks (derivado de la familia de paquete con `DeriveAppContainerSidFromAppContainerName`), no a “todas las apps”.
- O, como mínimo, validar en el servidor el cliente con `GetNamedPipeClientProcessId`, consultar el token del proceso y comprobar que pertenece al paquete/familia esperados antes de aceptar el primer mensaje.
- Requiere pruebas en hardware/Game Bar para no romper la conexión del widget.

---

### H2 — `LaunchUrl` permitía ejecutar binarios locales (CRÍTICO — CORREGIDO)

**Evidencia:** `XboxGamingBarHelper/Startup/Program.PipeHandlers.cs`, bloque `LaunchUrl`.

El handler hacía:

```csharp
Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
```

`FileName` no se restringía a URLs: cualquier cliente del pipe podía enviar una ruta a un `.exe`, un `.bat`, un protocolo registrado (`ms-settings:`, etc.) o un comando, y el helper elevado lo lanzaba.

**Corrección aplicada:** solo se aceptan URLs absolutas con esquema `http`/`https`; en caso contrario se rechaza y se devuelve NACK.

---

### H3 — `InstallUpdate` aceptaba rutas locales y URLs arbitrarias (ALTA — CORREGIDO)

**Evidencia:** `XboxGamingBarHelper/Startup/Program.PipeHandlers.cs`, bloque `Function.InstallUpdate`.

- Aceptaba una ruta local a cualquier `.msixbundle` existente y la lanzaba con `Process.Start(UseShellExecute = true)`.
- Aceptaba cualquier URL, la descargaba como ZIP, la extraía y ejecutaba el `.msixbundle` encontrado.

**Corrección aplicada:**
- En builds **Release** solo se aceptan URLs `https` cuyo host sea `github.com`/`githubusercontent.com` (o subdominio real).
- Las rutas `.msixbundle` locales quedan compiladas únicamente bajo `#if DEBUG`.
- Se conserva el flujo de actualización normal desde releases de GitHub.

---

### H4 — Bypass de allowlist por comprobación de sufijo (ALTA — CORREGIDO)

**Evidencia:**
- `Services/GoTweaksUpdateService.cs`
- `Services/LenovoDriverCheckService.cs`

Código original:

```csharp
host.EndsWith("github.com")
host.EndsWith("lenovo.com")
```

Acepta dominios controlados por un atacante como `evilgithub.com`, `notlenovo.com` o `github.com.evil.tld`.

**Corrección aplicada:** nuevo validador compartido `Core/UrlSecurity.cs` que exige coincidencia exacta de host o subdominio con frontera de punto (`.dominio`), además de HTTPS obligatorio. Se usa en actualización, drivers Lenovo e instalación de actualizaciones.

---

### H5 — Helper elevado en ruta escribible por el usuario (ALTA — DOCUMENTADO)

**Evidencia:**
- `Services/HelperDeploymentService.cs`: `HelperFolder` = `%LOCALAPPDATA%\Packages\PlayandBuildCustom.10365195AA1EC_8edemd50ez3gg\LocalCache\GoTweaks\Helper`.
- `Services/ScheduledTaskService.cs`: tarea `ONLOGON` con `/RL HIGHEST` que ejecuta `XboxGamingBarHelper.exe` desde esa carpeta.

El usuario (o cualquier malware en su contexto) puede **reemplazar el ejecutable** en esa ruta. En el siguiente inicio de sesión, la tarea elevada lo ejecuta como administrador → escalada de privilegios local.

**Recomendación:**
- Desplegar el helper en `%ProgramFiles%\GoTweaks\Helper` con ACL de administrador, o
- Registrar el helper como servicio de Windows con su propio SID, o
- Verificar la firma Authenticode del binario antes de cada ejecución elevada y abortar si no coincide con el publisher esperado.

---

### H6 — Instaladores descargados sin verificación de firma (MEDIA — DOCUMENTADO)

**Evidencia:**
- `Performance/InstallPawnIOProperty.cs` (PawnIO)
- `Settings/InstallUsbipProperty.cs` (usbip-win2)
- `Services/LenovoDriverCheckService.cs` (drivers Lenovo)

Los instaladores se descargan por HTTPS y se ejecutan con privilegios elevados **sin comprobar Authenticode ni un hash fijado**. HTTPS protege el transporte, pero no protege frente a un CDN comprometido, un cambio de contenido o un error de configuración del proveedor.

**Recomendación:** `WinVerifyTrust` + publisher esperado (y, si es posible, hash SHA-256 fijado por versión) antes de lanzar el instalador.

---

### H7 — Autoactualización MSIX sin fijar identidad/publisher (MEDIA — DOCUMENTADO)

**Evidencia:** `Services/GoTweaksUpdateService.cs` + flujo del widget.

Se descarga el `.msixbundle` del release y se instala con `Add-AppxPackage`. La validación real la hace AppX (firma y cadena de confianza), pero no se comprueba explícitamente que el paquete tenga la identidad `PlayandBuildCustom.10365195AA1EC` ni el publisher `CN=dg`.

**Recomendación:** inspeccionar el manifiesto del bundle/paquete antes de instalar y rechazar identidades distintas.

---

### H8 — Componentes de acceso a kernel/hardware (ALTA, riesgo aceptado — DOCUMENTADO)

Se incluyen binarios que dan acceso de bajo nivel:

- `WinRing0x64.dll` — acceso a puertos/PCI/MSR.
- `inpoutx64.dll` — acceso directo a puertos de E/S.
- `libryzenadj.dll` — ajuste de límites de potencia AMD (SMU).

No son maliciosos y son coherentes con la funcionalidad (TDP, ventiladores, sensores), pero **amplían enormemente el impacto** de cualquier fallo de privilegios: quien controle el proceso elevado puede escribir en hardware. Deben mantenerse solo si son imprescindibles y con el mínimo privilegio posible.

---

### H9 — Binarios sin firma Authenticode (INFORMATIVO)

Firmados correctamente:

- `PresentMon.exe` — firmado por **Intel** (válido).

Sin firma o sin cadena de confianza verificable en el entorno de auditoría:

- `ADLXCSharpBind.dll`, `GamepadMotion.dll`, `inpoutx64.dll`, `libryzenadj.dll`, `libviiper.dll`, `RTSSSharedMemoryNET.dll`, `WinRing0x64.dll`, `Install.exe`.

`libviiper.dll` está documentada en `THIRD-PARTY-NOTICES.md` (GPLv3, fuente en `corando98/VIIPER`). No se encontró nada sospechoso en su procedencia declarada, pero al no estar firmados no hay una garantía criptográfica de integridad más allá del hash del repositorio.

---

## 4. Búsqueda de código malicioso — resultados

- **Scripts:** solo 4 `.ps1` legítimos (instalación, desinstalación, empaquetado y utilidades). Sin `-EncodedCommand`, sin descargas ocultas, sin `Invoke-Expression` sobre contenido remoto.
- **Red:** solo llamadas a APIs de GitHub, Lenovo y URLs fijas de PawnIO/USBip; sin endpoints de exfiltración ni telemetría encubierta.
- **Persistencia:** únicamente la tarea programada documentada para el helper; sin claves Run/RunOnce ocultas ni servicios no declarados.
- **Ofuscación:** no se encontró código ofuscado, empaquetado ni reflectivo anómalo.
- **Procesos:** lanzamientos coherentes con la funcionalidad (instaladores, PowerShell para AppX, utilidades del sistema).
- **CI:** workflows de build/publicación estándar; sin pasos que publiquen secretos ni artefactos fuera del repositorio.

**Conclusión:** el proyecto parece legítimo. Los riesgos son de **diseño y de superficie de ataque**, no de intención maliciosa.

---

## 5. Cambios aplicados en este fork

| Archivo | Cambio |
|---------|--------|
| `XboxGamingBarHelper/Core/UrlSecurity.cs` | **Nuevo.** Validación HTTPS + host exacto/subdominio real. |
| `XboxGamingBarHelper/XboxGamingBarHelper.csproj` | Incluye `Core\UrlSecurity.cs`. |
| `XboxGamingBarHelper/Startup/Program.PipeHandlers.cs` | `LaunchUrl` solo `http`/`https`; `InstallUpdate` solo HTTPS GitHub (rutas locales solo en `DEBUG`). |
| `XboxGamingBarHelper/Services/GoTweaksUpdateService.cs` | Allowlist corregida; exige asset `.msixbundle`. |
| `XboxGamingBarHelper/Services/LenovoDriverCheckService.cs` | Allowlist corregida en descarga simple y por lotes. |

### Verificación de compilación

`XboxGamingBarHelper` compila con **0 errores y 0 advertencias** usando .NET Framework 4.8 (reference assemblies vía paquete NuGet) y `dotnet build`. No se modificó ningún proyecto para lograr la compilación; solo se usaron rutas de referencia temporales fuera del repositorio.

---

## 6. Riesgos residuales y siguientes pasos recomendados

1. **Autenticar el cliente del named pipe** (H1) — el cambio de mayor impacto pendiente.
2. **Mover el helper a una ubicación no escribible por el usuario** o firmarlo y verificarlo antes de la ejecución elevada (H5).
3. **Verificar Authenticode/hash** de todo instalador descargado (H6).
4. **Fijar identidad y publisher** del MSIX de actualización (H7).
5. Revisar periódicamente los binarios de terceros y sus hashes (H8/H9).
6. Considerar reducir la superficie del pipe: separar comandos de solo lectura de los privilegiados y exigir confirmación explícita para operaciones destructivas.

---

## 7. Conclusión

GoTweaks **no contiene malware evidente** y su funcionalidad justifica la mayoría de sus componentes privilegiados. Aun así, el diseño actual asume que todo lo que se conecta al pipe es de confianza, y eso, unido a la ejecución elevada y al despliegue en una ruta escribible por el usuario, crea riesgos serios de escalada local. Las correcciones incluidas en este fork cierran las vías más directas (lanzamiento de ejecutables arbitrarios, instalación de paquetes arbitrarios y bypass de allowlists), pero **H1 y H5 requieren un cambio de arquitectura y pruebas en dispositivo real** antes de considerarse resueltos.
