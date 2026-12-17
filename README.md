# Sistema Multi-Usuario de Finanzas Personales (PC .NET + Celular PWA + cPanel MySQL)

Sistema completo para administrar **Dinero Ganado**, **Dinero Perdido / Gastos** (*Pasajes, Comida rápida, Bebidas, Galletas, Compras, Otros*) y **Cuentas Pendientes, Tiempo de Pago e Intereses** en **Soles (S/)**, con soporte **100% offline + sincronización automática** y **aislamiento multi-usuario** por cuenta (`user_id`).

## Componentes del proyecto

1. **`FinanzasApp/`** — App de escritorio nativa en **C# / .NET 10 (WPF)** + **SQLite** local con cola offline (`sync_queue`) y sincronización automática contra cPanel.
2. **`FinanzasWeb_cPanel/`** — Backend **PHP + MySQL (PDO)** multi-usuario (`api.php`) + App móvil instalable (**PWA**) offline-first para Android y iPhone.
3. **`FinanzasApp.Tests/`** — Pruebas unitarias xUnit (repositorio SQLite + sincronización offline multi-usuario).
4. **`Dist_Windows/`** *(generado con `publicar_windows.bat`)* — Ejecutable portable `FinanzasApp.exe` para distribuir a cualquier PC con Windows sin necesidad de instalar .NET.

## Cómo usar y compilar

- **Ejecutar en PC (desarrollo / Release):** doble clic en **`iniciar.bat`**.
- **Publicar nueva versión con auto-actualización (GitHub Releases):** doble clic en **`publicar_release.bat`** (sube versión, ejecuta pruebas, compila `Dist_Windows\FinanzasApp.exe` y genera `FinanzasApp_Windows_Portable.zip` + `.sha256`).
- **Subir versión web / móvil a cPanel:** subir y extraer **`FinanzasWeb_subir_a_cpanel.zip`** (ver `FinanzasWeb_cPanel/INSTRUCCIONES_CPANEL.md`).
- **Ejecutar pruebas unitarias:**
  ```powershell
  dotnet test FinanzasNet.sln -c Release
  ```
