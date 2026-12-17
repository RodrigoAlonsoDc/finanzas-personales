<?php
declare(strict_types=1);

/**
 * API REST Multi-Usuario en PHP + MySQL (PDO) para Control Financiero Personal (cPanel).
 * - Autenticación por Correo + Contraseña (password_hash / password_verify).
 * - Tokens firmados HMAC-SHA256 con aislamiento estricto por user_id en todas las tablas.
 * - Migración automática y segura desde instalaciones previas de un solo usuario.
 */

$config = require __DIR__ . '/config.php';
date_default_timezone_set($config['timezone'] ?? 'America/Lima');

header('Content-Type: application/json; charset=utf-8');
header('X-Content-Type-Options: nosniff');
header('Cache-Control: no-store, no-cache, must-revalidate');

const CATEGORIAS_GASTO = ['Pasajes', 'Comida rápida', 'Bebidas', 'Galletas', 'Compras', 'Otros'];

function json_response(array $data, int $status = 200): void
{
    http_response_code($status);
    echo json_encode($data, JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES);
    exit;
}

function get_json_body(): array
{
    $raw = file_get_contents('php://input');
    if ($raw === false || trim($raw) === '') {
        return [];
    }
    $decoded = json_decode($raw, true);
    return is_array($decoded) ? $decoded : [];
}

function make_token(array $user, string $secret): string
{
    $exp = time() + (60 * 60 * 24 * 30); // 30 días de sesión
    $payload = base64_encode(json_encode([
        'v' => 2,
        'uid' => (int) $user['id'],
        'email' => (string) $user['email'],
        'nombre' => (string) $user['nombre'],
        'rol' => (string) ($user['rol'] ?? 'user'),
        'exp' => $exp,
    ], JSON_UNESCAPED_UNICODE));
    $sig = hash_hmac('sha256', $payload, $secret);
    return $payload . '.' . $sig;
}

function verify_token(string $token, string $secret): ?array
{
    $parts = explode('.', $token);
    if (count($parts) !== 2) {
        return null;
    }
    [$payload, $sig] = $parts;
    $expected = hash_hmac('sha256', $payload, $secret);
    if (!hash_equals($expected, $sig)) {
        return null;
    }
    $data = json_decode((string) base64_decode($payload, true), true);
    if (!is_array($data) || !isset($data['exp']) || (int) $data['exp'] <= time()) {
        return null;
    }
    if (!isset($data['uid']) || (int) $data['uid'] <= 0) {
        return null;
    }
    return [
        'id' => (int) $data['uid'],
        'uid' => (int) $data['uid'],
        'email' => (string) ($data['email'] ?? ''),
        'nombre' => (string) ($data['nombre'] ?? ''),
        'rol' => (string) ($data['rol'] ?? 'user'),
    ];
}

function extract_token(): string
{
    if (!empty($_SERVER['HTTP_X_AUTH_TOKEN'])) {
        return trim((string) $_SERVER['HTTP_X_AUTH_TOKEN']);
    }
    $auth = $_SERVER['HTTP_AUTHORIZATION'] ?? $_SERVER['REDIRECT_HTTP_AUTHORIZATION'] ?? '';
    if (stripos($auth, 'Bearer ') === 0) {
        return trim(substr($auth, 7));
    }
    if (!empty($_GET['token'])) {
        return trim((string) $_GET['token']);
    }
    return '';
}

function db_connect(array $config): PDO
{
    $dsn = sprintf(
        'mysql:host=%s;dbname=%s;charset=utf8mb4',
        $config['db_host'],
        $config['db_name']
    );
    return new PDO($dsn, $config['db_user'], $config['db_pass'], [
        PDO::ATTR_ERRMODE => PDO::ERRMODE_EXCEPTION,
        PDO::ATTR_DEFAULT_FETCH_MODE => PDO::FETCH_ASSOC,
        PDO::ATTR_EMULATE_PREPARES => false,
    ]);
}

function column_exists(PDO $pdo, string $table, string $column): bool
{
    $st = $pdo->prepare(
        'SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = ? AND COLUMN_NAME = ?'
    );
    $st->execute([$table, $column]);
    return (int) $st->fetchColumn() > 0;
}

/**
 * Crea la tabla usuarios y agrega columnas user_id si la base viene de la versión v1.
 * Conserva el 100% de los registros previos asignándolos al usuario id = 1.
 */
function ensure_multiuser_schema(PDO $pdo): void
{
    $pdo->exec(
        "CREATE TABLE IF NOT EXISTS usuarios (
            id INT AUTO_INCREMENT PRIMARY KEY,
            nombre VARCHAR(120) NOT NULL,
            email VARCHAR(180) NOT NULL UNIQUE,
            password_hash VARCHAR(255) NOT NULL,
            rol VARCHAR(20) NOT NULL DEFAULT 'user',
            activo TINYINT(1) NOT NULL DEFAULT 1,
            created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
            INDEX idx_usuarios_email (email)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci"
    );

    if (!column_exists($pdo, 'ingresos', 'user_id')) {
        $pdo->exec('ALTER TABLE ingresos ADD COLUMN user_id INT NOT NULL DEFAULT 1 AFTER id, ADD INDEX idx_ingresos_user_fecha (user_id, fecha)');
    }
    if (!column_exists($pdo, 'gastos', 'user_id')) {
        $pdo->exec('ALTER TABLE gastos ADD COLUMN user_id INT NOT NULL DEFAULT 1 AFTER id, ADD INDEX idx_gastos_user_fecha (user_id, fecha), ADD INDEX idx_gastos_user_categoria (user_id, categoria)');
    }
    if (!column_exists($pdo, 'cuentas_pendientes', 'user_id')) {
        $pdo->exec('ALTER TABLE cuentas_pendientes ADD COLUMN user_id INT NOT NULL DEFAULT 1 AFTER id, ADD INDEX idx_cuentas_user_estado_venc (user_id, estado, fecha_vencimiento)');
    }
    if (!column_exists($pdo, 'pagos_cuentas', 'user_id')) {
        $pdo->exec('ALTER TABLE pagos_cuentas ADD COLUMN user_id INT NOT NULL DEFAULT 1 AFTER id, ADD INDEX idx_pagos_user_cuenta (user_id, cuenta_id), ADD INDEX idx_pagos_user_fecha (user_id, fecha)');
    }
    if (!column_exists($pdo, 'presupuestos', 'user_id')) {
        $pdo->exec('ALTER TABLE presupuestos ADD COLUMN user_id INT NOT NULL DEFAULT 1 FIRST, DROP PRIMARY KEY, ADD PRIMARY KEY (user_id, clave)');
    }
}

function seed_user_presupuestos(PDO $pdo, int $uid): void
{
    $st = $pdo->prepare('INSERT IGNORE INTO presupuestos (user_id, clave, monto) VALUES (?, ?, 0.00)');
    foreach (array_merge(CATEGORIAS_GASTO, ['Meta de Ahorro']) as $k) {
        $st->execute([$uid, $k]);
    }
}

function validate_date(string $raw): string
{
    $txt = trim($raw);
    if ($txt === '') {
        return date('Y-m-d');
    }
    $dt = DateTime::createFromFormat('Y-m-d', $txt);
    if (!$dt || $dt->format('Y-m-d') !== $txt) {
        throw new InvalidArgumentException("Fecha inválida '$txt'. Usa formato AAAA-MM-DD.");
    }
    return $txt;
}

function fecha_filtro_sql(string $col, string $periodo): array
{
    $hoy = new DateTimeImmutable('today');
    switch ($periodo) {
        case 'Hoy':
            return ["$col = :fechaFiltro", [':fechaFiltro' => $hoy->format('Y-m-d')]];
        case 'Últimos 7 días':
            return ["$col >= :fechaFiltro", [':fechaFiltro' => $hoy->modify('-6 days')->format('Y-m-d')]];
        case 'Este mes':
            return ["$col >= :fechaFiltro", [':fechaFiltro' => $hoy->format('Y-m-01')]];
        case 'Últimos 30 días':
            return ["$col >= :fechaFiltro", [':fechaFiltro' => $hoy->modify('-29 days')->format('Y-m-d')]];
        default:
            return ['', []];
    }
}

function enrich_cuenta(array $row): array
{
    $orig = round((float) $row['monto_original'], 2);
    $cap = round((float) $row['capital_pagado'], 2);
    $inte = round((float) $row['interes_pagado'], 2);
    $saldo = max(0.0, round($orig - $cap, 2));
    $progreso = $orig > 0 ? min(100.0, round(($cap / $orig) * 100.0, 1)) : 0.0;

    $hoy = new DateTimeImmutable('today');
    $venc = DateTimeImmutable::createFromFormat('Y-m-d', (string) $row['fecha_vencimiento']) ?: $hoy;
    $dias = (int) $hoy->diff($venc)->format('%r%a');

    if ($row['estado'] === 'Pagado') {
        $urgencia = 'ok';
        $estadoTiempo = 'Pagado';
    } elseif ($dias < 0) {
        $urgencia = 'vencido';
        $estadoTiempo = 'Vencido (' . abs($dias) . 'd)';
    } elseif ($dias === 0) {
        $urgencia = 'vencido';
        $estadoTiempo = 'Vence HOY';
    } elseif ($dias <= 5) {
        $urgencia = 'pronto';
        $estadoTiempo = "En {$dias} días";
    } else {
        $urgencia = 'normal';
        $estadoTiempo = "{$dias} días";
    }

    return [
        'id' => (int) $row['id'],
        'tipo_acreedor' => (string) ($row['tipo_acreedor'] ?: 'Entidad'),
        'acreedor' => (string) $row['acreedor'],
        'descripcion' => (string) ($row['descripcion'] ?? ''),
        'monto_original' => $orig,
        'tasa_interes' => round((float) $row['tasa_interes'], 2),
        'fecha_inicio' => (string) $row['fecha_inicio'],
        'fecha_vencimiento' => (string) $row['fecha_vencimiento'],
        'plazo_cuotas' => (int) $row['plazo_cuotas'],
        'cuotas_pagadas' => (int) $row['cuotas_pagadas'],
        'capital_pagado' => $cap,
        'interes_pagado' => $inte,
        'saldo_pendiente' => $saldo,
        'progreso_pct' => $progreso,
        'dias_restantes' => $dias,
        'urgencia' => $urgencia,
        'estado_tiempo' => $estadoTiempo,
        'estado' => (string) $row['estado'],
    ];
}

function get_presupuestos(PDO $pdo, int $uid): array
{
    $map = [];
    foreach (array_merge(CATEGORIAS_GASTO, ['Meta de Ahorro']) as $k) {
        $map[$k] = 0.0;
    }
    $stmt = $pdo->prepare('SELECT clave, monto FROM presupuestos WHERE user_id = ?');
    $stmt->execute([$uid]);
    foreach ($stmt->fetchAll() as $r) {
        $map[$r['clave']] = round((float) $r['monto'], 2);
    }
    return $map;
}

$action = trim((string) ($_GET['action'] ?? ''));
$method = strtoupper($_SERVER['REQUEST_METHOD'] ?? 'GET');
$secret = (string) ($config['app_secret'] ?? 'default_secret');
$allowRegistration = !array_key_exists('allow_registration', $config) || (bool) $config['allow_registration'];

try {
    $pdo = db_connect($config);

    // ------------------------------------------------------------------
    // 1. RUTAS PÚBLICAS DE AUTENTICACIÓN MULTI-USUARIO
    // ------------------------------------------------------------------
    if ($action === 'auth_info') {
        ensure_multiuser_schema($pdo);
        $totalUsers = (int) $pdo->query('SELECT COUNT(*) FROM usuarios')->fetchColumn();
        json_response([
            'ok' => true,
            'multi_user' => true,
            'allow_registration' => $allowRegistration || $totalUsers === 0,
            'has_users' => $totalUsers > 0,
        ]);
    }

    if ($action === 'register' && $method === 'POST') {
        ensure_multiuser_schema($pdo);
        $totalUsers = (int) $pdo->query('SELECT COUNT(*) FROM usuarios')->fetchColumn();
        if (!$allowRegistration && $totalUsers > 0) {
            json_response(['ok' => false, 'error' => 'El registro de nuevos usuarios está deshabilitado por el administrador.'], 403);
        }

        $body = get_json_body();
        $nombre = trim((string) ($body['nombre'] ?? ''));
        $email = mb_strtolower(trim((string) ($body['email'] ?? '')));
        $password = (string) ($body['password'] ?? '');

        if (mb_strlen($nombre) < 2) {
            throw new InvalidArgumentException('Escribe tu nombre (mínimo 2 caracteres).');
        }
        if (!filter_var($email, FILTER_VALIDATE_EMAIL)) {
            throw new InvalidArgumentException('Ingresa un correo electrónico válido.');
        }
        if (mb_strlen($password) < 6) {
            throw new InvalidArgumentException('La contraseña debe tener al menos 6 caracteres.');
        }

        $exists = $pdo->prepare('SELECT id FROM usuarios WHERE email = ? LIMIT 1');
        $exists->execute([$email]);
        if ($exists->fetch()) {
            json_response(['ok' => false, 'error' => 'Este correo ya está registrado. Inicia sesión con tu contraseña.'], 409);
        }

        // El primer usuario creado es administrador (id = 1 hereda los datos previos migrados)
        $rol = $totalUsers === 0 ? 'admin' : 'user';
        $hash = password_hash($password, PASSWORD_DEFAULT);

        $ins = $pdo->prepare('INSERT INTO usuarios (nombre, email, password_hash, rol, activo) VALUES (?, ?, ?, ?, 1)');
        $ins->execute([$nombre, $email, $hash, $rol]);
        $uid = (int) $pdo->lastInsertId();

        seed_user_presupuestos($pdo, $uid);

        $userObj = [
            'id' => $uid,
            'nombre' => $nombre,
            'email' => $email,
            'rol' => $rol,
        ];

        json_response([
            'ok' => true,
            'token' => make_token($userObj, $secret),
            'user' => $userObj,
        ], 201);
    }

    if ($action === 'login' && $method === 'POST') {
        ensure_multiuser_schema($pdo);
        $body = get_json_body();
        $email = mb_strtolower(trim((string) ($body['email'] ?? '')));
        $password = (string) ($body['password'] ?? '');

        if ($email === '' || $password === '') {
            json_response(['ok' => false, 'error' => 'Ingresa tu correo y contraseña.'], 400);
        }

        $st = $pdo->prepare('SELECT id, nombre, email, password_hash, rol, activo FROM usuarios WHERE email = ? LIMIT 1');
        $st->execute([$email]);
        $row = $st->fetch();

        if (!$row || (int) $row['activo'] !== 1 || !password_verify($password, (string) $row['password_hash'])) {
            usleep(350000); // Pausa anti fuerza bruta
            json_response(['ok' => false, 'error' => 'Correo o contraseña incorrectos.'], 401);
        }

        $userObj = [
            'id' => (int) $row['id'],
            'nombre' => (string) $row['nombre'],
            'email' => (string) $row['email'],
            'rol' => (string) $row['rol'],
        ];

        json_response([
            'ok' => true,
            'token' => make_token($userObj, $secret),
            'user' => $userObj,
        ]);
    }

    // ------------------------------------------------------------------
    // 2. VALIDACIÓN DE TOKEN (AISLAMIENTO ESTRICTO POR USER_ID)
    // ------------------------------------------------------------------
    $authUser = verify_token(extract_token(), $secret);

    if ($action === 'check_auth' || $action === 'me') {
        if ($authUser === null) {
            json_response(['ok' => false, 'error' => 'Sesión no autorizada.'], 401);
        }
        json_response([
            'ok' => true,
            'user' => [
                'id' => $authUser['id'],
                'nombre' => $authUser['nombre'],
                'email' => $authUser['email'],
                'rol' => $authUser['rol'],
            ],
        ]);
    }

    if ($authUser === null) {
        json_response(['ok' => false, 'error' => 'Sesión no autorizada. Inicia sesión con tu cuenta.'], 401);
    }

    $uid = (int) $authUser['uid'];

    switch ($action) {
        // --------------------------------------------------------------
        // RESUMEN GENERAL (AISLADO POR USER_ID)
        // --------------------------------------------------------------
        case 'resumen': {
            $periodo = (string) ($_GET['periodo'] ?? 'Todo');
            [$cond, $params] = fecha_filtro_sql('fecha', $periodo);
            $params[':uid'] = $uid;
            $where = $cond !== '' ? "WHERE user_id = :uid AND $cond" : 'WHERE user_id = :uid';

            $st = $pdo->prepare("SELECT COALESCE(SUM(monto), 0) FROM ingresos $where");
            $st->execute($params);
            $totalIngresos = round((float) $st->fetchColumn(), 2);

            $st = $pdo->prepare("SELECT COALESCE(SUM(monto), 0) FROM gastos $where");
            $st->execute($params);
            $totalGastos = round((float) $st->fetchColumn(), 2);

            $st = $pdo->prepare("SELECT categoria, COALESCE(SUM(monto), 0) AS total, COUNT(*) AS cantidad FROM gastos $where GROUP BY categoria");
            $st->execute($params);
            $gastosPorCat = array_fill_keys(CATEGORIAS_GASTO, 0.0);
            $conteoPorCat = array_fill_keys(CATEGORIAS_GASTO, 0);
            foreach ($st->fetchAll() as $r) {
                $cat = (string) $r['categoria'];
                $gastosPorCat[$cat] = round((float) $r['total'], 2);
                $conteoPorCat[$cat] = (int) $r['cantidad'];
            }

            $st = $pdo->prepare("SELECT COALESCE(SUM(monto_capital), 0) AS cap, COALESCE(SUM(monto_interes), 0) AS inte FROM pagos_cuentas $where");
            $st->execute($params);
            $rp = $st->fetch();
            $capPagadoPeriodo = round((float) ($rp['cap'] ?? 0), 2);
            $intPagadoPeriodo = round((float) ($rp['inte'] ?? 0), 2);

            $stCue = $pdo->prepare(
                "SELECT * FROM cuentas_pendientes WHERE user_id = ? ORDER BY CASE WHEN estado = 'Pagado' THEN 1 ELSE 0 END ASC, fecha_vencimiento ASC, id DESC"
            );
            $stCue->execute([$uid]);
            $cuentas = array_map('enrich_cuenta', $stCue->fetchAll());
            $cuentasActivas = array_values(array_filter($cuentas, fn($c) => $c['estado'] !== 'Pagado'));

            $totalPendiente = round(array_sum(array_column($cuentasActivas, 'saldo_pendiente')), 2);
            $totalCapHist = round(array_sum(array_column($cuentas, 'capital_pagado')), 2);
            $totalIntHist = round(array_sum(array_column($cuentas, 'interes_pagado')), 2);
            $cuentasVencidas = count(array_filter($cuentasActivas, fn($c) => $c['urgencia'] === 'vencido'));

            $interesMostrado = $periodo === 'Todo' ? $totalIntHist : $intPagadoPeriodo;
            $balanceNeto = round($totalIngresos - $totalGastos - $capPagadoPeriodo - $interesMostrado, 2);
            $pctGastado = $totalIngresos > 0 ? round(($totalGastos / $totalIngresos) * 100.0, 1) : 0.0;

            $presupuestos = get_presupuestos($pdo, $uid);
            $metaAhorro = (float) ($presupuestos['Meta de Ahorro'] ?? 0.0);
            $metaPct = $metaAhorro > 0 ? min(100.0, max(0.0, round(($balanceNeto / $metaAhorro) * 100.0, 1))) : 0.0;

            $maxCat = max(1.0, max($gastosPorCat));
            $categorias = [];
            foreach (CATEGORIAS_GASTO as $cat) {
                $val = $gastosPorCat[$cat];
                $lim = (float) ($presupuestos[$cat] ?? 0.0);
                $pct = $totalGastos > 0 ? round(($val / $totalGastos) * 100.0, 1) : 0.0;
                $denom = $lim > 0 ? max($lim, $val) : $maxCat;
                $barPct = $denom > 0 ? min(100.0, round(($val / $denom) * 100.0, 1)) : 0.0;
                $categorias[] = [
                    'categoria' => $cat,
                    'total' => $val,
                    'cantidad' => $conteoPorCat[$cat],
                    'porcentaje' => $pct,
                    'porcentaje_barra' => $barPct,
                    'limite' => $lim,
                    'excedido' => $lim > 0 && $val > $lim,
                ];
            }
            usort($categorias, fn($a, $b) => $b['total'] <=> $a['total']);
            foreach ($categorias as $idx => &$item) {
                $item['ranking'] = $idx + 1;
            }
            unset($item);

            $mayor = ($categorias[0]['total'] ?? 0) > 0 ? $categorias[0] : null;
            $excedidas = array_values(array_map(
                fn($c) => $c['categoria'],
                array_filter($categorias, fn($c) => $c['excedido'])
            ));

            json_response([
                'ok' => true,
                'resumen' => [
                    'periodo' => $periodo,
                    'total_ingresos' => $totalIngresos,
                    'total_gastos' => $totalGastos,
                    'total_pendiente' => $totalPendiente,
                    'total_capital_pagado_historico' => $totalCapHist,
                    'interes_pagado' => $interesMostrado,
                    'interes_pagado_historico' => $totalIntHist,
                    'balance_neto' => $balanceNeto,
                    'pct_gastado' => $pctGastado,
                    'ahorro_potencial_30' => round($totalGastos * 0.30, 2),
                    'mayor_fuga_categoria' => $mayor ? $mayor['categoria'] : 'Ninguna',
                    'mayor_fuga_monto' => $mayor ? $mayor['total'] : 0.0,
                    'meta_ahorro' => $metaAhorro,
                    'meta_ahorro_pct' => $metaPct,
                    'cantidad_cuentas_activas' => count($cuentasActivas),
                    'cuentas_vencidas' => $cuentasVencidas,
                    'categorias' => $categorias,
                    'categorias_excedidas' => $excedidas,
                    'cuentas' => $cuentas,
                    'cuentas_activas' => $cuentasActivas,
                    'presupuestos' => $presupuestos,
                ],
            ]);
        }

        // --------------------------------------------------------------
        // INGRESOS
        // --------------------------------------------------------------
        case 'ingresos': {
            if ($method === 'GET') {
                $periodo = (string) ($_GET['periodo'] ?? 'Todo');
                [$cond, $params] = fecha_filtro_sql('fecha', $periodo);
                $params[':uid'] = $uid;
                $where = $cond !== '' ? "WHERE user_id = :uid AND $cond" : 'WHERE user_id = :uid';
                $st = $pdo->prepare("SELECT id, fecha, concepto, categoria, monto, notas FROM ingresos $where ORDER BY fecha DESC, id DESC");
                $st->execute($params);
                $rows = array_map(function ($r) {
                    $r['id'] = (int) $r['id'];
                    $r['monto'] = round((float) $r['monto'], 2);
                    return $r;
                }, $st->fetchAll());
                json_response(['ok' => true, 'items' => $rows]);
            }

            $body = get_json_body();
            if ($method === 'POST') {
                $fecha = validate_date((string) ($body['fecha'] ?? ''));
                $cat = trim((string) ($body['categoria'] ?? 'Sueldo')) ?: 'Sueldo';
                $concepto = trim((string) ($body['concepto'] ?? '')) ?: "Ingreso de $cat";
                $monto = round((float) ($body['monto'] ?? 0), 2);
                if ($monto <= 0) {
                    throw new InvalidArgumentException('El monto ganado debe ser mayor a 0.');
                }
                $notas = trim((string) ($body['notas'] ?? ''));

                $st = $pdo->prepare('INSERT INTO ingresos (user_id, fecha, concepto, categoria, monto, notas) VALUES (?, ?, ?, ?, ?, ?)');
                $st->execute([$uid, $fecha, $concepto, $cat, $monto, $notas]);
                json_response(['ok' => true, 'id' => (int) $pdo->lastInsertId()], 201);
            }

            if ($method === 'PUT') {
                $id = (int) ($body['id'] ?? 0);
                $fecha = validate_date((string) ($body['fecha'] ?? ''));
                $cat = trim((string) ($body['categoria'] ?? 'Otros'));
                $concepto = trim((string) ($body['concepto'] ?? ''));
                $monto = round((float) ($body['monto'] ?? 0), 2);
                $notas = trim((string) ($body['notas'] ?? ''));
                if ($id <= 0 || $concepto === '' || $monto <= 0) {
                    throw new InvalidArgumentException('Datos inválidos para actualizar el ingreso.');
                }
                $st = $pdo->prepare('UPDATE ingresos SET fecha = ?, concepto = ?, categoria = ?, monto = ?, notas = ? WHERE id = ? AND user_id = ?');
                $st->execute([$fecha, $concepto, $cat, $monto, $notas, $id, $uid]);
                json_response(['ok' => true]);
            }

            if ($method === 'DELETE') {
                $id = (int) ($_GET['id'] ?? $body['id'] ?? 0);
                if ($id <= 0) {
                    throw new InvalidArgumentException('ID de ingreso inválido.');
                }
                $st = $pdo->prepare('DELETE FROM ingresos WHERE id = ? AND user_id = ?');
                $st->execute([$id, $uid]);
                json_response(['ok' => true]);
            }
            break;
        }

        // --------------------------------------------------------------
        // GASTOS / DINERO PERDIDO
        // --------------------------------------------------------------
        case 'gastos': {
            if ($method === 'GET') {
                $periodo = (string) ($_GET['periodo'] ?? 'Todo');
                $cat = trim((string) ($_GET['categoria'] ?? 'Todas'));
                [$cond, $params] = fecha_filtro_sql('fecha', $periodo);
                $params[':uid'] = $uid;
                $clauses = ['user_id = :uid'];
                if ($cond !== '') {
                    $clauses[] = $cond;
                }
                if ($cat !== '' && $cat !== 'Todas') {
                    $clauses[] = 'categoria = :cat';
                    $params[':cat'] = $cat;
                }
                $where = 'WHERE ' . implode(' AND ', $clauses);
                $st = $pdo->prepare("SELECT id, fecha, categoria, descripcion, monto, es_fuga FROM gastos $where ORDER BY fecha DESC, id DESC");
                $st->execute($params);
                $rows = array_map(function ($r) {
                    $r['id'] = (int) $r['id'];
                    $r['monto'] = round((float) $r['monto'], 2);
                    $r['es_fuga'] = (int) $r['es_fuga'] === 1;
                    return $r;
                }, $st->fetchAll());
                json_response(['ok' => true, 'items' => $rows]);
            }

            $body = get_json_body();
            if ($method === 'POST') {
                $fecha = validate_date((string) ($body['fecha'] ?? ''));
                $cat = trim((string) ($body['categoria'] ?? 'Otros')) ?: 'Otros';
                $desc = trim((string) ($body['descripcion'] ?? '')) ?: "Gasto en $cat";
                $monto = round((float) ($body['monto'] ?? 0), 2);
                if ($monto <= 0) {
                    throw new InvalidArgumentException('El monto gastado debe ser mayor a 0.');
                }
                $esFuga = !isset($body['es_fuga']) || (bool) $body['es_fuga'] ? 1 : 0;

                $st = $pdo->prepare('INSERT INTO gastos (user_id, fecha, categoria, descripcion, monto, es_fuga) VALUES (?, ?, ?, ?, ?, ?)');
                $st->execute([$uid, $fecha, $cat, $desc, $monto, $esFuga]);
                json_response(['ok' => true, 'id' => (int) $pdo->lastInsertId()], 201);
            }

            if ($method === 'PUT') {
                $id = (int) ($body['id'] ?? 0);
                $fecha = validate_date((string) ($body['fecha'] ?? ''));
                $cat = trim((string) ($body['categoria'] ?? 'Otros'));
                $desc = trim((string) ($body['descripcion'] ?? '')) ?: "Gasto en $cat";
                $monto = round((float) ($body['monto'] ?? 0), 2);
                $esFuga = !empty($body['es_fuga']) ? 1 : 0;
                if ($id <= 0 || $monto <= 0) {
                    throw new InvalidArgumentException('Datos inválidos para actualizar el gasto.');
                }
                $st = $pdo->prepare('UPDATE gastos SET fecha = ?, categoria = ?, descripcion = ?, monto = ?, es_fuga = ? WHERE id = ? AND user_id = ?');
                $st->execute([$fecha, $cat, $desc, $monto, $esFuga, $id, $uid]);
                json_response(['ok' => true]);
            }

            if ($method === 'DELETE') {
                $id = (int) ($_GET['id'] ?? $body['id'] ?? 0);
                if ($id <= 0) {
                    throw new InvalidArgumentException('ID de gasto inválido.');
                }
                $st = $pdo->prepare('DELETE FROM gastos WHERE id = ? AND user_id = ?');
                $st->execute([$id, $uid]);
                json_response(['ok' => true]);
            }
            break;
        }

        // --------------------------------------------------------------
        // CUENTAS PENDIENTES Y PAGOS
        // --------------------------------------------------------------
        case 'cuentas': {
            if ($method === 'GET') {
                $stCue = $pdo->prepare(
                    "SELECT * FROM cuentas_pendientes WHERE user_id = ? ORDER BY CASE WHEN estado = 'Pagado' THEN 1 ELSE 0 END ASC, fecha_vencimiento ASC, id DESC"
                );
                $stCue->execute([$uid]);
                $cuentasRows = $stCue->fetchAll();

                $stPag = $pdo->prepare(
                    'SELECT p.id, p.cuenta_id, c.acreedor, p.fecha, p.monto_capital, p.monto_interes, p.notas
                     FROM pagos_cuentas p
                     JOIN cuentas_pendientes c ON c.id = p.cuenta_id AND c.user_id = p.user_id
                     WHERE p.user_id = ?
                     ORDER BY p.fecha DESC, p.id DESC'
                );
                $stPag->execute([$uid]);
                $pagosRows = $stPag->fetchAll();

                $pagos = array_map(function ($p) {
                    $cap = round((float) $p['monto_capital'], 2);
                    $inte = round((float) $p['monto_interes'], 2);
                    return [
                        'id' => (int) $p['id'],
                        'cuenta_id' => (int) $p['cuenta_id'],
                        'acreedor' => (string) $p['acreedor'],
                        'fecha' => (string) $p['fecha'],
                        'monto_capital' => $cap,
                        'monto_interes' => $inte,
                        'total' => round($cap + $inte, 2),
                        'notas' => (string) ($p['notas'] ?? ''),
                    ];
                }, $pagosRows);
                json_response([
                    'ok' => true,
                    'cuentas' => array_map('enrich_cuenta', $cuentasRows),
                    'pagos' => $pagos,
                ]);
            }

            $body = get_json_body();
            if ($method === 'POST') {
                $tipo = trim((string) ($body['tipo_acreedor'] ?? 'Entidad')) ?: 'Entidad';
                $acreedor = trim((string) ($body['acreedor'] ?? ''));
                if ($acreedor === '') {
                    throw new InvalidArgumentException('Escribe el nombre de la entidad o persona.');
                }
                $desc = trim((string) ($body['descripcion'] ?? ''));
                $monto = round((float) ($body['monto_original'] ?? 0), 2);
                if ($monto <= 0) {
                    throw new InvalidArgumentException('El monto capital debe ser mayor a 0.');
                }
                $tasa = max(0.0, round((float) ($body['tasa_interes'] ?? 0), 2));
                $fIni = validate_date((string) ($body['fecha_inicio'] ?? ''));
                $fVenc = validate_date((string) ($body['fecha_vencimiento'] ?? ''));
                $plazo = max(1, (int) ($body['plazo_cuotas'] ?? 1));
                $intIni = max(0.0, round((float) ($body['interes_inicial'] ?? 0), 2));

                $pdo->beginTransaction();
                $st = $pdo->prepare(
                    "INSERT INTO cuentas_pendientes
                     (user_id, tipo_acreedor, acreedor, descripcion, monto_original, tasa_interes, fecha_inicio, fecha_vencimiento, plazo_cuotas, cuotas_pagadas, capital_pagado, interes_pagado, estado)
                     VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, 0, 0.00, ?, 'Pendiente')"
                );
                $st->execute([$uid, $tipo, $acreedor, $desc, $monto, $tasa, $fIni, $fVenc, $plazo, $intIni]);
                $cid = (int) $pdo->lastInsertId();

                if ($intIni > 0) {
                    $sp = $pdo->prepare(
                        "INSERT INTO pagos_cuentas (user_id, cuenta_id, fecha, monto_capital, monto_interes, notas) VALUES (?, ?, ?, 0.00, ?, 'Interés inicial registrado')"
                    );
                    $sp->execute([$uid, $cid, $fIni, $intIni]);
                }
                $pdo->commit();
                json_response(['ok' => true, 'id' => $cid], 201);
            }

            if ($method === 'PUT') {
                $id = (int) ($body['id'] ?? 0);
                $tipo = trim((string) ($body['tipo_acreedor'] ?? 'Entidad')) ?: 'Entidad';
                $acreedor = trim((string) ($body['acreedor'] ?? ''));
                $desc = trim((string) ($body['descripcion'] ?? ''));
                $monto = round((float) ($body['monto_original'] ?? 0), 2);
                $tasa = max(0.0, round((float) ($body['tasa_interes'] ?? 0), 2));
                $fIni = validate_date((string) ($body['fecha_inicio'] ?? ''));
                $fVenc = validate_date((string) ($body['fecha_vencimiento'] ?? ''));
                $plazo = max(1, (int) ($body['plazo_cuotas'] ?? 1));
                if ($id <= 0 || $acreedor === '' || $monto <= 0) {
                    throw new InvalidArgumentException('Datos inválidos para actualizar la cuenta.');
                }

                $cur = $pdo->prepare('SELECT capital_pagado, interes_pagado, cuotas_pagadas FROM cuentas_pendientes WHERE id = ? AND user_id = ?');
                $cur->execute([$id, $uid]);
                $row = $cur->fetch();
                if (!$row) {
                    throw new InvalidArgumentException('Cuenta no encontrada.');
                }
                $cap = (float) $row['capital_pagado'];
                $inte = (float) $row['interes_pagado'];
                $cuotasPagadas = min((int) $row['cuotas_pagadas'], $plazo);
                $estado = $cap >= $monto - 0.009 ? 'Pagado' : (($cap > 0 || $inte > 0) ? 'Parcial' : 'Pendiente');

                $st = $pdo->prepare(
                    'UPDATE cuentas_pendientes
                     SET tipo_acreedor = ?, acreedor = ?, descripcion = ?, monto_original = ?, tasa_interes = ?,
                         fecha_inicio = ?, fecha_vencimiento = ?, plazo_cuotas = ?, cuotas_pagadas = ?, estado = ?
                     WHERE id = ? AND user_id = ?'
                );
                $st->execute([$tipo, $acreedor, $desc, $monto, $tasa, $fIni, $fVenc, $plazo, $cuotasPagadas, $estado, $id, $uid]);
                json_response(['ok' => true]);
            }

            if ($method === 'DELETE') {
                $id = (int) ($_GET['id'] ?? $body['id'] ?? 0);
                if ($id <= 0) {
                    throw new InvalidArgumentException('ID de cuenta inválido.');
                }
                $st = $pdo->prepare('DELETE FROM cuentas_pendientes WHERE id = ? AND user_id = ?');
                $st->execute([$id, $uid]);
                json_response(['ok' => true]);
            }
            break;
        }

        // --------------------------------------------------------------
        // REGISTRAR PAGO DE CUENTA (CAPITAL + INTERÉS)
        // --------------------------------------------------------------
        case 'pago_cuenta': {
            if ($method !== 'POST') {
                json_response(['ok' => false, 'error' => 'Método no permitido'], 405);
            }
            $body = get_json_body();
            $cid = (int) ($body['cuenta_id'] ?? 0);
            $fecha = validate_date((string) ($body['fecha'] ?? ''));
            $cap = max(0.0, round((float) ($body['monto_capital'] ?? 0), 2));
            $inte = max(0.0, round((float) ($body['monto_interes'] ?? 0), 2));
            $sumarCuota = !isset($body['sumar_cuota']) || (bool) $body['sumar_cuota'];
            $notas = trim((string) ($body['notas'] ?? ''));
            $nuevoVenc = trim((string) ($body['nueva_fecha_vencimiento'] ?? ''));
            if ($nuevoVenc !== '') {
                $nuevoVenc = validate_date($nuevoVenc);
            }

            if ($cid <= 0 || ($cap == 0.0 && $inte == 0.0)) {
                throw new InvalidArgumentException('Ingresa un monto de capital o interés mayor a 0.');
            }

            $pdo->beginTransaction();
            $st = $pdo->prepare('SELECT * FROM cuentas_pendientes WHERE id = ? AND user_id = ? FOR UPDATE');
            $st->execute([$cid, $uid]);
            $row = $st->fetch();
            if (!$row) {
                $pdo->rollBack();
                throw new InvalidArgumentException('Cuenta pendiente no encontrada.');
            }

            $ins = $pdo->prepare('INSERT INTO pagos_cuentas (user_id, cuenta_id, fecha, monto_capital, monto_interes, notas) VALUES (?, ?, ?, ?, ?, ?)');
            $ins->execute([$uid, $cid, $fecha, $cap, $inte, $notas]);

            $nuevoCap = round((float) $row['capital_pagado'] + $cap, 2);
            $nuevoInt = round((float) $row['interes_pagado'] + $inte, 2);
            $plazo = (int) $row['plazo_cuotas'];
            $nuevasCuotas = min($plazo, (int) $row['cuotas_pagadas'] + ($sumarCuota ? 1 : 0));
            $orig = (float) $row['monto_original'];

            if ($nuevoCap >= $orig - 0.009) {
                $estado = 'Pagado';
                $nuevasCuotas = $plazo;
            } elseif ($nuevoCap > 0 || $nuevoInt > 0) {
                $estado = 'Parcial';
            } else {
                $estado = 'Pendiente';
            }

            $vencFinal = $nuevoVenc !== '' ? $nuevoVenc : (string) $row['fecha_vencimiento'];
            $upd = $pdo->prepare(
                'UPDATE cuentas_pendientes SET capital_pagado = ?, interes_pagado = ?, cuotas_pagadas = ?, estado = ?, fecha_vencimiento = ? WHERE id = ? AND user_id = ?'
            );
            $upd->execute([$nuevoCap, $nuevoInt, $nuevasCuotas, $estado, $vencFinal, $cid, $uid]);
            $pdo->commit();
            json_response(['ok' => true]);
        }

        // --------------------------------------------------------------
        // PRESUPUESTOS Y METAS
        // --------------------------------------------------------------
        case 'presupuestos': {
            if ($method === 'GET') {
                json_response(['ok' => true, 'presupuestos' => get_presupuestos($pdo, $uid)]);
            }
            if ($method === 'POST') {
                $body = get_json_body();
                $limites = $body['presupuestos'] ?? $body;
                if (!is_array($limites)) {
                    throw new InvalidArgumentException('Formato de presupuestos inválido.');
                }
                $pdo->beginTransaction();
                $st = $pdo->prepare(
                    'INSERT INTO presupuestos (user_id, clave, monto) VALUES (?, ?, ?) ON DUPLICATE KEY UPDATE monto = VALUES(monto)'
                );
                foreach ($limites as $clave => $monto) {
                    $st->execute([$uid, (string) $clave, max(0.0, round((float) $monto, 2))]);
                }
                $pdo->commit();
                json_response(['ok' => true]);
            }
            break;
        }

        // --------------------------------------------------------------
        // EXPORTAR CSV PARA EXCEL (SOLO DATOS DEL USUARIO ACTUAL)
        // --------------------------------------------------------------
        case 'export_csv': {
            $tipo = (string) ($_GET['tipo'] ?? 'gastos');
            header('Content-Type: text/csv; charset=utf-8');
            header('Content-Disposition: attachment; filename="finanzas_' . preg_replace('/[^a-z]/', '', $tipo) . '_' . date('Ymd_His') . '.csv"');
            $out = fopen('php://output', 'w');
            fwrite($out, "\xEF\xBB\xBF"); // BOM UTF-8 para Excel

            if ($tipo === 'ingresos') {
                fputcsv($out, ['ID', 'Fecha', 'Concepto', 'Categoría', 'Monto (S/)', 'Notas']);
                $st = $pdo->prepare('SELECT id, fecha, concepto, categoria, monto, notas FROM ingresos WHERE user_id = ? ORDER BY fecha DESC, id DESC');
                $st->execute([$uid]);
                foreach ($st->fetchAll() as $r) {
                    fputcsv($out, [$r['id'], $r['fecha'], $r['concepto'], $r['categoria'], number_format((float) $r['monto'], 2, '.', ''), $r['notas']]);
                }
            } elseif ($tipo === 'cuentas') {
                fputcsv($out, ['ID', 'Tipo', 'Acreedor', 'Original (S/)', 'Capital Pagado', 'Saldo Pendiente', 'Interés Pagado', 'Tasa %', 'Inicio', 'Vencimiento', 'Cuotas', 'Estado']);
                $st = $pdo->prepare('SELECT * FROM cuentas_pendientes WHERE user_id = ? ORDER BY fecha_vencimiento ASC');
                $st->execute([$uid]);
                foreach ($st->fetchAll() as $row) {
                    $c = enrich_cuenta($row);
                    fputcsv($out, [
                        $c['id'], $c['tipo_acreedor'], $c['acreedor'],
                        number_format($c['monto_original'], 2, '.', ''),
                        number_format($c['capital_pagado'], 2, '.', ''),
                        number_format($c['saldo_pendiente'], 2, '.', ''),
                        number_format($c['interes_pagado'], 2, '.', ''),
                        number_format($c['tasa_interes'], 2, '.', ''),
                        $c['fecha_inicio'], $c['fecha_vencimiento'],
                        $c['cuotas_pagadas'] . '/' . $c['plazo_cuotas'], $c['estado'],
                    ]);
                }
            } else {
                fputcsv($out, ['ID', 'Fecha', 'Categoría', 'Descripción', 'Monto (S/)', 'Es Fuga']);
                $st = $pdo->prepare('SELECT id, fecha, categoria, descripcion, monto, es_fuga FROM gastos WHERE user_id = ? ORDER BY fecha DESC, id DESC');
                $st->execute([$uid]);
                foreach ($st->fetchAll() as $r) {
                    fputcsv($out, [$r['id'], $r['fecha'], $r['categoria'], $r['descripcion'], number_format((float) $r['monto'], 2, '.', ''), $r['es_fuga'] ? 'Sí' : 'No']);
                }
            }
            fclose($out);
            exit;
        }

        // --------------------------------------------------------------
        // CARGAR DATOS DE EJEMPLO (SOLO PARA EL USUARIO ACTUAL)
        // --------------------------------------------------------------
        case 'cargar_ejemplo': {
            if ($method !== 'POST') {
                json_response(['ok' => false, 'error' => 'Método no permitido'], 405);
            }
            $hoy = new DateTimeImmutable('today');
            $d = fn(int $off) => $hoy->modify(($off >= 0 ? '+' : '') . $off . ' days')->format('Y-m-d');

            $pdo->beginTransaction();
            $stIng = $pdo->prepare('INSERT INTO ingresos (user_id, fecha, concepto, categoria, monto, notas) VALUES (?, ?, ?, ?, ?, ?)');
            $stIng->execute([$uid, $d(-8), 'Quincena trabajo principal', 'Sueldo', 1450.00, 'Pago quincenal']);
            $stIng->execute([$uid, $d(-4), 'Servicio técnico PC', 'Trabajo Extra', 220.00, 'Mantenimiento']);
            $stIng->execute([$uid, $d(-1), 'Venta de accesorios', 'Ventas', 160.00, 'Pago por Yape']);

            $stGas = $pdo->prepare('INSERT INTO gastos (user_id, fecha, categoria, descripcion, monto, es_fuga) VALUES (?, ?, ?, ?, ?, 1)');
            $gastosDemo = [
                [$uid, $d(-6), 'Pasajes', 'Micro ida y vuelta', 12.50],
                [$uid, $d(-5), 'Comida rápida', 'Pollo broaster con papas', 18.00],
                [$uid, $d(-5), 'Bebidas', 'Gaseosa y agua', 7.50],
                [$uid, $d(-4), 'Galletas', 'Galletas Oreo y snack', 6.00],
                [$uid, $d(-3), 'Compras', 'Audífonos bluetooth', 85.00],
                [$uid, $d(-2), 'Bebidas', 'Café helado', 12.00],
                [$uid, $d(-1), 'Comida rápida', 'Hamburguesa doble', 22.00],
                [$uid, $d(0), 'Pasajes', 'Taxi rápido', 15.00],
            ];
            foreach ($gastosDemo as $g) {
                $stGas->execute($g);
            }

            $stCue = $pdo->prepare(
                "INSERT INTO cuentas_pendientes (user_id, tipo_acreedor, acreedor, descripcion, monto_original, tasa_interes, fecha_inicio, fecha_vencimiento, plazo_cuotas, cuotas_pagadas, capital_pagado, interes_pagado, estado)
                 VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)"
            );
            $stCue->execute([$uid, 'Entidad', 'Tarjeta de Crédito BCP', 'Compras en cuotas', 800.00, 4.5, $d(-25), $d(3), 4, 1, 200.00, 36.00, 'Parcial']);
            $c1 = (int) $pdo->lastInsertId();
            $stPag = $pdo->prepare('INSERT INTO pagos_cuentas (user_id, cuenta_id, fecha, monto_capital, monto_interes, notas) VALUES (?, ?, ?, ?, ?, ?)');
            $stPag->execute([$uid, $c1, $d(-10), 200.00, 36.00, 'Cuota 1']);

            $stCue->execute([$uid, 'Persona', 'Préstamo Personal', 'Emergencia familiar', 1200.00, 3.2, $d(-40), $d(-2), 6, 1, 200.00, 38.40, 'Parcial']);
            $c2 = (int) $pdo->lastInsertId();
            $stPag->execute([$uid, $c2, $d(-15), 200.00, 38.40, 'Cuota 1']);

            $stCue->execute([$uid, 'Entidad', 'Internet y Celular', 'Recibo mensual', 130.00, 0.0, $d(-15), $d(11), 1, 0, 0.00, 0.00, 'Pendiente']);

            $stPre = $pdo->prepare('INSERT INTO presupuestos (user_id, clave, monto) VALUES (?, ?, ?) ON DUPLICATE KEY UPDATE monto = VALUES(monto)');
            foreach (['Pasajes' => 60, 'Comida rápida' => 50, 'Bebidas' => 35, 'Galletas' => 25, 'Compras' => 120, 'Otros' => 50, 'Meta de Ahorro' => 800] as $k => $v) {
                $stPre->execute([$uid, $k, $v]);
            }
            $pdo->commit();
            json_response(['ok' => true]);
        }

        default:
            json_response(['ok' => false, 'error' => 'Acción no encontrada'], 404);
    }
} catch (InvalidArgumentException $e) {
    json_response(['ok' => false, 'error' => $e->getMessage()], 400);
} catch (PDOException $e) {
    if (isset($pdo) && $pdo->inTransaction()) {
        $pdo->rollBack();
    }
    json_response(['ok' => false, 'error' => 'Error de base de datos MySQL. Revisa config.php y schema.sql.'], 500);
} catch (Throwable $e) {
    json_response(['ok' => false, 'error' => 'Error interno del servidor.'], 500);
}
