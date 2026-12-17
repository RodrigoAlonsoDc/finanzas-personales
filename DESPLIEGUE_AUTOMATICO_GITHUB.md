# Despliegue Automático: GitHub → cPanel (con Llaves SSH) + Releases Windows

Con los workflows que ya están en `.github/workflows/`:
1. **Cada `git push` a `main`** que modifique `FinanzasWeb_cPanel/` sube los cambios **automáticamente** a tu subdominio en cPanel (sin hacer pull/deploy manual) y **nunca toca tu `config.php`** ni el certificado HTTPS (`.well-known/`).
2. **Cada etiqueta de versión (`git tag v1.1.0 && git push --tags`)** compila automáticamente `FinanzasApp.exe` en los servidores de GitHub y publica el **GitHub Release** con firma SHA-256 para que todas las PCs reciban la actualización en 1 clic.

---

## Paso 1: Generar el par de llaves SSH (solo se hace 1 vez)

### Opción A (desde tu PC en PowerShell — más rápido)
Ejecuta esto en una carpeta temporal (NO dentro del proyecto):
```powershell
ssh-keygen -t ed25519 -C "github-actions-cpanel" -f "$env:USERPROFILE\.ssh\cpanel_finanzas" -N '""'
```
Esto crea 2 archivos:
- **Llave pública:** `%USERPROFILE%\.ssh\cpanel_finanzas.pub` → se pega en **cPanel**.
- **Llave privada:** `%USERPROFILE%\.ssh\cpanel_finanzas` → se pega en **GitHub Secrets**.

### Opción B (directamente desde cPanel)
1. En **cPanel → Acceso SSH → Administrar claves SSH → Generar una nueva clave**.
2. Crea la clave **sin contraseña (passphrase vacío)**, pulsa **Administrar → Autorizar** en la clave pública, y descarga/copia la **clave privada**.

---

## Paso 2: Autorizar la llave pública en cPanel
1. Entra a **cPanel → Acceso SSH → Administrar claves SSH → Importar clave**.
2. En **Clave pública**, pega todo el contenido de `cpanel_finanzas.pub` (deja vacía la caja de clave privada) y dale a **Importar**.
3. Regresa a la lista de claves públicas, haz clic en **Administrar** junto a la clave recién importada y pulsa **Autorizar (Authorize)**.

*(Nota: si tu cPanel no muestra "Acceso SSH", puedes avisarme y cambiamos el workflow a FTPS en 10 segundos.)*

---

## Paso 3: Agregar los 5 Secrets en tu repositorio de GitHub
En tu repositorio de GitHub entra a: **Settings → Secrets and variables → Actions → New repository secret** y crea:

| Nombre del Secret | Qué poner |
|---|---|
| `CPANEL_HOST` | Tu dominio o IP del servidor cPanel (ej. `mrmendz.com.pe`) |
| `CPANEL_USER` | Tu usuario de inicio de sesión de cPanel |
| `CPANEL_PORT` | Puerto SSH de tu hosting (normalmente `22`; algunos cPanel usan `2222` o `7822`) |
| `CPANEL_SSH_KEY` | Todo el contenido de tu **llave privada** (`cpanel_finanzas`, incluyendo las líneas `BEGIN` y `END`) |
| `CPANEL_TARGET_DIR` | Ruta completa del subdominio en cPanel (ej. `/home/tuusuario/public_html/finanzas.mrmendz.com.pe/`) |

---

## Paso 4: Subir tu proyecto a GitHub (primera vez)
```powershell
git init -b main
git add .
git commit -m "Sistema multi-usuario Finanzas (PC + Celular PWA + Auto-deploy)"
git remote add origin https://github.com/TU_USUARIO/TU_REPOSITORIO.git
git push -u origin main
```

¡Listo! Desde ese momento:
- **Actualizar web / celular en cPanel:** solo haces `git add .`, `git commit -m "mejora"` y `git push` → en ~15 segundos ya está en vivo en tu subdominio (puedes verlo en la pestaña **Actions** de GitHub).
- **Lanzar nueva versión de Windows (`FinanzasApp.exe`) a todos los usuarios:**
  ```powershell
  git tag v1.0.0
  git push origin v1.0.0
  ```
  GitHub compila, corre las 12 pruebas y publica el Release automáticamente.
