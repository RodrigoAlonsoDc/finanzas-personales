-- =====================================================================
-- Migración segura a Multi-Usuario (CONSERVA todos tus datos existentes)
-- Nota: api.php también ejecuta esta migración automáticamente al iniciar
-- sesión o registrar tu primera cuenta, pero puedes ejecutarla aquí si
-- prefieres hacerlo manualmente desde phpMyAdmin.
-- Todos los registros previos quedarán asignados al primer usuario (id=1).
-- =====================================================================

SET NAMES utf8mb4;

CREATE TABLE IF NOT EXISTS usuarios (
    id INT AUTO_INCREMENT PRIMARY KEY,
    nombre VARCHAR(120) NOT NULL,
    email VARCHAR(180) NOT NULL UNIQUE,
    password_hash VARCHAR(255) NOT NULL,
    rol VARCHAR(20) NOT NULL DEFAULT 'user',
    activo TINYINT(1) NOT NULL DEFAULT 1,
    created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    INDEX idx_usuarios_email (email)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

ALTER TABLE ingresos
    ADD COLUMN user_id INT NOT NULL DEFAULT 1 AFTER id,
    ADD INDEX idx_ingresos_user_fecha (user_id, fecha);

ALTER TABLE gastos
    ADD COLUMN user_id INT NOT NULL DEFAULT 1 AFTER id,
    ADD INDEX idx_gastos_user_fecha (user_id, fecha),
    ADD INDEX idx_gastos_user_categoria (user_id, categoria);

ALTER TABLE cuentas_pendientes
    ADD COLUMN user_id INT NOT NULL DEFAULT 1 AFTER id,
    ADD INDEX idx_cuentas_user_estado_venc (user_id, estado, fecha_vencimiento);

ALTER TABLE pagos_cuentas
    ADD COLUMN user_id INT NOT NULL DEFAULT 1 AFTER id,
    ADD INDEX idx_pagos_user_cuenta (user_id, cuenta_id),
    ADD INDEX idx_pagos_user_fecha (user_id, fecha);

ALTER TABLE presupuestos
    ADD COLUMN user_id INT NOT NULL DEFAULT 1 FIRST,
    DROP PRIMARY KEY,
    ADD PRIMARY KEY (user_id, clave);
