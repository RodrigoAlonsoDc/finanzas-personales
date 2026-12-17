-- =====================================================================
-- Base de Datos MySQL Multi-Usuario para Control Financiero Personal
-- Importar este archivo desde phpMyAdmin en una base de datos nueva.
-- (Si ya tenías las tablas anteriores, usa migrate_multiuser.sql)
-- =====================================================================

SET NAMES utf8mb4;
SET time_zone = '-05:00';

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

CREATE TABLE IF NOT EXISTS ingresos (
    id INT AUTO_INCREMENT PRIMARY KEY,
    user_id INT NOT NULL DEFAULT 1,
    fecha DATE NOT NULL,
    concepto VARCHAR(200) NOT NULL,
    categoria VARCHAR(80) NOT NULL,
    monto DECIMAL(12,2) NOT NULL DEFAULT 0.00,
    notas VARCHAR(300) NOT NULL DEFAULT '',
    created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    INDEX idx_ingresos_user_fecha (user_id, fecha)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS gastos (
    id INT AUTO_INCREMENT PRIMARY KEY,
    user_id INT NOT NULL DEFAULT 1,
    fecha DATE NOT NULL,
    categoria VARCHAR(80) NOT NULL,
    descripcion VARCHAR(250) NOT NULL,
    monto DECIMAL(12,2) NOT NULL DEFAULT 0.00,
    es_fuga TINYINT(1) NOT NULL DEFAULT 1,
    created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    INDEX idx_gastos_user_fecha (user_id, fecha),
    INDEX idx_gastos_user_categoria (user_id, categoria)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS cuentas_pendientes (
    id INT AUTO_INCREMENT PRIMARY KEY,
    user_id INT NOT NULL DEFAULT 1,
    tipo_acreedor VARCHAR(30) NOT NULL DEFAULT 'Entidad',
    acreedor VARCHAR(180) NOT NULL,
    descripcion VARCHAR(250) NOT NULL DEFAULT '',
    monto_original DECIMAL(12,2) NOT NULL,
    tasa_interes DECIMAL(6,2) NOT NULL DEFAULT 0.00,
    fecha_inicio DATE NOT NULL,
    fecha_vencimiento DATE NOT NULL,
    plazo_cuotas INT NOT NULL DEFAULT 1,
    cuotas_pagadas INT NOT NULL DEFAULT 0,
    capital_pagado DECIMAL(12,2) NOT NULL DEFAULT 0.00,
    interes_pagado DECIMAL(12,2) NOT NULL DEFAULT 0.00,
    estado VARCHAR(30) NOT NULL DEFAULT 'Pendiente',
    created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    INDEX idx_cuentas_user_estado_venc (user_id, estado, fecha_vencimiento)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS pagos_cuentas (
    id INT AUTO_INCREMENT PRIMARY KEY,
    user_id INT NOT NULL DEFAULT 1,
    cuenta_id INT NOT NULL,
    fecha DATE NOT NULL,
    monto_capital DECIMAL(12,2) NOT NULL DEFAULT 0.00,
    monto_interes DECIMAL(12,2) NOT NULL DEFAULT 0.00,
    notas VARCHAR(250) NOT NULL DEFAULT '',
    created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    INDEX idx_pagos_user_cuenta (user_id, cuenta_id),
    INDEX idx_pagos_user_fecha (user_id, fecha),
    CONSTRAINT fk_pagos_cuenta
        FOREIGN KEY (cuenta_id) REFERENCES cuentas_pendientes(id)
        ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS presupuestos (
    user_id INT NOT NULL DEFAULT 1,
    clave VARCHAR(80) NOT NULL,
    monto DECIMAL(12,2) NOT NULL DEFAULT 0.00,
    PRIMARY KEY (user_id, clave)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
