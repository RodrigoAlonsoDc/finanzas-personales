# Guía rápida — Sistema Multi-Usuario en cPanel (Celular + PC)

Todos los archivos web están dentro de **`FinanzasWeb_cPanel`** y empaquetados listos para subir en **`FinanzasWeb_subir_a_cpanel.zip`**.

---

## Paso 1: Subdominio con HTTPS en cPanel
1. En **cPanel → Dominios**, crea tu subdominio (ej. `finanzas.mrmendz.com.pe`).
2. Activa **Forzar redirección HTTPS (En)** para que funcione como PWA instalable en Android y iPhone.

---

## Paso 2: Base de Datos MySQL (Multi-Usuario)
- **Instalación nueva:** importa **`schema.sql`** en **phpMyAdmin**.
- **Si ya tenías instalada la versión anterior (con PIN):**
  - ¡No pierdes ningún dato! Al subir el nuevo `api.php` y crear tu primera cuenta de usuario, **`api.php` migra automáticamente** las 5 tablas agregando `user_id` y asignando todos tus registros previos a tu cuenta principal (`id = 1`, rol `admin`).
  - *(Opcionalmente también tienes **`migrate_multiuser.sql`** por si prefieres ejecutarlo manualmente en phpMyAdmin).*

---

## Paso 3: `config.php`
Tu archivo **`config.php`** conserva tus credenciales MySQL y `app_secret`. Opcionalmente puedes agregar `'allow_registration' => false` si en el futuro deseas cerrar el registro público de nuevos usuarios:

```php
return [
    'db_host' => 'localhost',
    'db_name' => 'tuusuario_finanzas',
    'db_user' => 'tuusuario_finuser',
    'db_pass' => 'TU_CONTRASENA_REAL',
    'app_secret' => 'tu_clave_larga_aleatoria',
    'allow_registration' => true, // false para cerrar nuevos registros
    'timezone' => 'America/Lima',
];
```

---

## Paso 4: Subir los archivos al subdominio
1. En **cPanel → Administrador de archivos**, entra a `/public_html/tu-subdominio.mrmendz.com.pe`.
2. Sube **`FinanzasWeb_subir_a_cpanel.zip`** y dale clic derecho → **Extraer (Extract)** (reemplazando los archivos anteriores).
3. Elimina el archivo `.zip` del servidor.

---

## Paso 5: Crear tu cuenta principal (Admin) e invitar más usuarios
1. Abre `https://tu-subdominio.mrmendz.com.pe` en tu celular (o desde la app de escritorio Windows).
2. Ve a la pestaña **Crear Cuenta** y registra tu **Nombre**, **Correo** y **Contraseña** (mín. 6 caracteres).
   - El **primer usuario** registrado automáticamente recibe rol **`admin`** (`id = 1`) y conserva cualquier dato previo que ya estuviera en la base.
3. Cualquier otro usuario que se registre (desde su celular o desde el `.exe` de Windows) tendrá su **propio espacio 100% aislado** por `user_id` — nadie puede ver ni modificar los datos de otro usuario.

---

## Paso 6: App de escritorio Windows portable (`.exe`)
- Ejecuta **`publicar_windows.bat`** o usa la carpeta **`Dist_Windows/`** para compartir el programa con otros usuarios de Windows (no necesitan instalar .NET).
- Cada usuario abre `FinanzasApp.exe`, hace clic en **`☁ Iniciar sesión (cPanel)`**, inicia sesión o crea su cuenta, y trabaja **100% offline con sincronización automática** entre su PC y su celular.
