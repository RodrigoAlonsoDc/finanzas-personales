<?php
declare(strict_types=1);

/**
 * Plantilla de configuración (copiar como config.php en cPanel y colocar tus datos reales).
 * IMPORTANTE: config.php está en .gitignore y nunca se sobrescribe en el despliegue automático.
 */
return [
    'db_host' => 'localhost',
    'db_name' => 'TU_USUARIO_CPANEL_finanzas',
    'db_user' => 'TU_USUARIO_CPANEL_user',
    'db_pass' => 'TU_CONTRASENA_MYSQL',

    // Frase secreta larga y aleatoria para firmar los tokens de sesión (HMAC-SHA256)
    'app_secret' => 'CAMBIA_ESTO_POR_UNA_FRASE_LARGA_Y_ALEATORIA',

    // true = cualquiera puede crear su cuenta; false = solo usuarios existentes pueden entrar
    'allow_registration' => true,

    'timezone' => 'America/Lima',
];
