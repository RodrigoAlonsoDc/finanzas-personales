(() => {
  'use strict';

  const API_URL = './api.php';
  const TOKEN_KEY = 'finanzas_auth_token_v2';
  const USER_KEY = 'finanzas_auth_user_v2';
  const OFFLINE_CREDS_KEY = 'finanzas_offline_creds_v2';

  function localDbKey(uid) {
    return `finanzas_local_db_u${uid || 0}`;
  }
  function syncQueueKey(uid) {
    return `finanzas_sync_queue_u${uid || 0}`;
  }

  const CATEGORIAS_GASTO = ['Pasajes', 'Comida rápida', 'Bebidas', 'Galletas', 'Compras', 'Otros'];
  const CAT_COLORS = {
    'Pasajes': '#111111',
    'Comida rápida': '#2E2E2E',
    'Bebidas': '#525252',
    'Galletas': '#737373',
    'Compras': '#9CA3AF',
    'Otros': '#CBD5E1'
  };

  function defaultLocalDB() {
    const presupuestos = { 'Meta de Ahorro': 0 };
    CATEGORIAS_GASTO.forEach((c) => { presupuestos[c] = 0; });
    return { ingresos: [], gastos: [], cuentas: [], pagos: [], presupuestos };
  }

  function loadJson(key, fallback) {
    try {
      const raw = localStorage.getItem(key);
      return raw ? JSON.parse(raw) : fallback;
    } catch {
      return fallback;
    }
  }

  function saveJson(key, val) {
    try {
      localStorage.setItem(key, JSON.stringify(val));
    } catch {
      // Ignorar si almacenamiento lleno
    }
  }

  const savedUser = loadJson(USER_KEY, null);

  const state = {
    token: localStorage.getItem(TOKEN_KEY) || '',
    user: savedUser,
    authMode: 'login',
    db: savedUser ? loadJson(localDbKey(savedUser.id), defaultLocalDB()) : defaultLocalDB(),
    queue: savedUser ? loadJson(syncQueueKey(savedUser.id), []) : [],
    syncing: false,
    syncOkTimer: null,
    area: 'menu',
    subIng: 'submenu',
    subGas: 'submenu',
    subCue: 'submenu',
    catIng: 'Sueldo',
    catGas: 'Pasajes',
    tipoCue: 'Entidad',
    ultimoGuardado: 'gasto',
    overlayShownAt: 0,
    periodo: 'Todo',
    resumen: null,
    deferredPrompt: null
  };

  const $ = (id) => document.getElementById(id);

  function fmtSoles(v) {
    const n = Number(v) || 0;
    const sign = n < 0 ? '-' : '';
    return `${sign}S/ ${Math.abs(n).toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 })}`;
  }

  function round2(n) {
    return Math.round((Number(n) || 0) * 100) / 100;
  }

  function hoyIso(offsetDays = 0) {
    const d = new Date();
    d.setDate(d.getDate() + offsetDays);
    const y = d.getFullYear();
    const m = String(d.getMonth() + 1).padStart(2, '0');
    const day = String(d.getDate()).padStart(2, '0');
    return `${y}-${m}-${day}`;
  }

  function esc(str) {
    return String(str ?? '')
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;');
  }

  async function hashPin(pin) {
    const txt = `finanzas_salt_2026::${pin}`;
    if (window.crypto && window.crypto.subtle) {
      const buf = new TextEncoder().encode(txt);
      const digest = await crypto.subtle.digest('SHA-256', buf);
      return Array.from(new Uint8Array(digest)).map((b) => b.toString(16).padStart(2, '0')).join('');
    }
    // Fallback simple si no hay crypto.subtle
    let h = 2166136261;
    for (let i = 0; i < txt.length; i++) {
      h ^= txt.charCodeAt(i);
      h = Math.imul(h, 16777619);
    }
    return (h >>> 0).toString(16);
  }

  function persistLocal() {
    if (!state.user || !state.user.id) return;
    saveJson(localDbKey(state.user.id), state.db);
    saveJson(syncQueueKey(state.user.id), state.queue);
    actualizarIndicadorSync();
  }

  // ---------------- INDICADOR VISUAL DE ESTADO OFFLINE / SYNC ----------------
  function actualizarIndicadorSync(flashSuccess = false) {
    const pill = $('sync-pill');
    if (!pill) return;

    if (state.syncOkTimer) {
      clearTimeout(state.syncOkTimer);
      state.syncOkTimer = null;
    }

    pill.classList.remove('sync-ok', 'sync-pending');

    if (state.syncing) {
      pill.textContent = `↻ Sincronizando (${state.queue.length})...`;
      pill.classList.add('sync-pending');
      pill.classList.remove('hidden');
      return;
    }

    const pendientes = state.queue.length;
    if (!navigator.onLine) {
      pill.textContent = pendientes > 0
        ? `Sin internet • ${pendientes} pendiente${pendientes === 1 ? '' : 's'}`
        : 'Modo sin internet';
      pill.classList.add('sync-pending');
      pill.classList.remove('hidden');
      return;
    }

    if (pendientes > 0) {
      pill.textContent = `↻ ${pendientes} pendiente${pendientes === 1 ? '' : 's'} por subir`;
      pill.classList.add('sync-pending');
      pill.classList.remove('hidden');
      return;
    }

    if (flashSuccess) {
      pill.textContent = '✓ Sincronizado con cPanel';
      pill.classList.add('sync-ok');
      pill.classList.remove('hidden');
      state.syncOkTimer = setTimeout(() => {
        pill.classList.add('hidden');
      }, 2600);
      return;
    }

    pill.classList.add('hidden');
  }

  // ---------------- API RED CON DETECCIÓN DE ERROR DE CONEXIÓN ----------------
  async function apiFetch(action, options = {}) {
    const { method = 'GET', params = {}, body = null } = options;
    const qs = new URLSearchParams({ action, ...params });
    const headers = {};
    if (state.token) headers['X-Auth-Token'] = state.token;
    if (body !== null) headers['Content-Type'] = 'application/json';

    let res;
    try {
      res = await fetch(`${API_URL}?${qs.toString()}`, {
        method,
        headers,
        body: body !== null ? JSON.stringify(body) : undefined
      });
    } catch {
      const err = new Error('Sin conexión a internet');
      err.isNetworkError = true;
      throw err;
    }

    const data = await res.json().catch(() => ({ ok: false, error: 'Respuesta inválida del servidor' }));
    if (res.status === 401 && action !== 'login') {
      const err = new Error('Sesión vencida. Ingresa tu PIN.');
      err.isAuthError = true;
      throw err;
    }
    if (!res.ok || data.ok === false) {
      const err = new Error(data.error || 'Error del servidor');
      err.status = res.status;
      throw err;
    }
    return data;
  }

  // ---------------- MOTOR OFFLINE: COLA DE SINCRONIZACIÓN ----------------
  function encolarOperacion(op) {
    state.queue.push({
      qid: `q_${Date.now()}_${Math.random().toString(36).slice(2, 7)}`,
      ...op
    });
    persistLocal();
  }

  async function sincronizarTodo(mostrarToastOk = false) {
    if (state.syncing) return;
    if (!navigator.onLine) {
      actualizarIndicadorSync();
      return;
    }
    if (!state.token) {
      actualizarIndicadorSync();
      return;
    }

    state.syncing = true;
    actualizarIndicadorSync();

    const tempIdMap = {};
    let huboCambiosSubidos = false;

    try {
      // 1) Subir cola pendiente en estricto orden FIFO
      while (state.queue.length > 0) {
        const op = state.queue[0];

        // Remapear IDs temporales negativos a los IDs reales de MySQL
        const params = { ...(op.params || {}) };
        const body = op.body ? { ...op.body } : null;

        if (params.id && Number(params.id) < 0 && tempIdMap[Number(params.id)]) {
          params.id = String(tempIdMap[Number(params.id)]);
        }
        if (body) {
          if (body.id && Number(body.id) < 0 && tempIdMap[Number(body.id)]) {
            body.id = tempIdMap[Number(body.id)];
          }
          if (body.cuenta_id && Number(body.cuenta_id) < 0 && tempIdMap[Number(body.cuenta_id)]) {
            body.cuenta_id = tempIdMap[Number(body.cuenta_id)];
          }
        }

        const resp = await apiFetch(op.action, { method: op.method, params, body });
        if (op.tempId && resp && resp.id) {
          tempIdMap[Number(op.tempId)] = Number(resp.id);
        }

        // Quitar de la cola solo cuando el servidor confirmó
        state.queue.shift();
        huboCambiosSubidos = true;
        if (state.user && state.user.id) saveJson(syncQueueKey(state.user.id), state.queue);
      }

      // 2) Descargar estado oficial desde MySQL para quedar 100% sincronizados
      const [rIng, rGas, rCue, rPre] = await Promise.all([
        apiFetch('ingresos', { params: { periodo: 'Todo' } }),
        apiFetch('gastos', { params: { periodo: 'Todo', categoria: 'Todas' } }),
        apiFetch('cuentas'),
        apiFetch('presupuestos')
      ]);

      state.db = {
        ingresos: rIng.items || [],
        gastos: rGas.items || [],
        cuentas: rCue.cuentas || [],
        pagos: rCue.pagos || [],
        presupuestos: rPre.presupuestos || defaultLocalDB().presupuestos
      };
      persistLocal();
      renderDesdeLocal();

      state.syncing = false;
      actualizarIndicadorSync(huboCambiosSubidos || mostrarToastOk);
    } catch (err) {
      state.syncing = false;
      if (err && err.isAuthError) {
        logoutToAuth('Sesión vencida. Inicia sesión nuevamente para sincronizar tus datos pendientes.');
        return;
      }
      // Si es error de red, la cola queda intacta para el próximo intento automático
      actualizarIndicadorSync();
    }
  }

  // ---------------- CÁLCULO LOCAL DEL RESUMEN (FUNCIONA 100% SIN INTERNET) ----------------
  function pasaFiltroPeriodo(fechaStr, periodo) {
    if (!fechaStr || periodo === 'Todo') return true;
    const hoy = hoyIso();
    if (periodo === 'Hoy') return fechaStr === hoy;
    if (periodo === 'Últimos 7 días') return fechaStr >= hoyIso(-6);
    if (periodo === 'Este mes') return fechaStr >= hoy.slice(0, 8) + '01';
    if (periodo === 'Últimos 30 días') return fechaStr >= hoyIso(-29);
    return true;
  }

  function enrichCuentaLocal(c) {
    const orig = round2(c.monto_original);
    const cap = round2(c.capital_pagado);
    const inte = round2(c.interes_pagado);
    const saldo = Math.max(0, round2(orig - cap));
    const progreso = orig > 0 ? Math.min(100, Math.round((cap / orig) * 1000) / 10) : 0;

    const hoyMs = new Date(hoyIso() + 'T00:00:00').getTime();
    const vencMs = new Date((c.fecha_vencimiento || hoyIso()) + 'T00:00:00').getTime();
    const dias = Math.round((vencMs - hoyMs) / 86400000);

    let urgencia = 'normal';
    let estadoTiempo = `${dias} días`;
    if (c.estado === 'Pagado') {
      urgencia = 'ok';
      estadoTiempo = 'Pagado';
    } else if (dias < 0) {
      urgencia = 'vencido';
      estadoTiempo = `Vencido (${Math.abs(dias)}d)`;
    } else if (dias === 0) {
      urgencia = 'vencido';
      estadoTiempo = 'Vence HOY';
    } else if (dias <= 5) {
      urgencia = 'pronto';
      estadoTiempo = `En ${dias} días`;
    }

    return {
      ...c,
      tipo_acreedor: c.tipo_acreedor || 'Entidad',
      monto_original: orig,
      capital_pagado: cap,
      interes_pagado: inte,
      saldo_pendiente: saldo,
      progreso_pct: progreso,
      dias_restantes: dias,
      urgencia,
      estado_tiempo: estadoTiempo
    };
  }

  function computeResumenLocal(periodo) {
    const ingresos = (state.db.ingresos || []).filter((i) => pasaFiltroPeriodo(i.fecha, periodo));
    const gastos = (state.db.gastos || []).filter((g) => pasaFiltroPeriodo(g.fecha, periodo));
    const pagosPeriodo = (state.db.pagos || []).filter((p) => pasaFiltroPeriodo(p.fecha, periodo));

    const totalIngresos = round2(ingresos.reduce((acc, i) => acc + Number(i.monto || 0), 0));
    const totalGastos = round2(gastos.reduce((acc, g) => acc + Number(g.monto || 0), 0));
    const capPagadoPeriodo = round2(pagosPeriodo.reduce((acc, p) => acc + Number(p.monto_capital || 0), 0));
    const intPagadoPeriodo = round2(pagosPeriodo.reduce((acc, p) => acc + Number(p.monto_interes || 0), 0));

    const gastosPorCat = {};
    const conteoPorCat = {};
    CATEGORIAS_GASTO.forEach((c) => { gastosPorCat[c] = 0; conteoPorCat[c] = 0; });
    gastos.forEach((g) => {
      const cat = g.categoria || 'Otros';
      gastosPorCat[cat] = round2((gastosPorCat[cat] || 0) + Number(g.monto || 0));
      conteoPorCat[cat] = (conteoPorCat[cat] || 0) + 1;
    });

    const cuentas = (state.db.cuentas || []).map(enrichCuentaLocal).sort((a, b) => {
      const pa = a.estado === 'Pagado' ? 1 : 0;
      const pb = b.estado === 'Pagado' ? 1 : 0;
      if (pa !== pb) return pa - pb;
      return String(a.fecha_vencimiento).localeCompare(String(b.fecha_vencimiento));
    });
    const cuentasActivas = cuentas.filter((c) => c.estado !== 'Pagado');

    const totalPendiente = round2(cuentasActivas.reduce((acc, c) => acc + c.saldo_pendiente, 0));
    const totalCapHist = round2(cuentas.reduce((acc, c) => acc + c.capital_pagado, 0));
    const totalIntHist = round2(cuentas.reduce((acc, c) => acc + c.interes_pagado, 0));
    const cuentasVencidas = cuentasActivas.filter((c) => c.urgencia === 'vencido').length;

    const interesMostrado = periodo === 'Todo' ? totalIntHist : intPagadoPeriodo;
    const balanceNeto = round2(totalIngresos - totalGastos - capPagadoPeriodo - interesMostrado);
    const pctGastado = totalIngresos > 0 ? Math.round((totalGastos / totalIngresos) * 1000) / 10 : 0;

    const presupuestos = state.db.presupuestos || defaultLocalDB().presupuestos;
    const metaAhorro = Number(presupuestos['Meta de Ahorro'] || 0);
    const metaPct = metaAhorro > 0
      ? Math.min(100, Math.max(0, Math.round((balanceNeto / metaAhorro) * 1000) / 10))
      : 0;

    const maxCat = Math.max(1, ...Object.values(gastosPorCat));
    const categorias = CATEGORIAS_GASTO.map((cat) => {
      const val = gastosPorCat[cat] || 0;
      const lim = Number(presupuestos[cat] || 0);
      const pct = totalGastos > 0 ? Math.round((val / totalGastos) * 1000) / 10 : 0;
      const denom = lim > 0 ? Math.max(lim, val) : maxCat;
      const barPct = denom > 0 ? Math.min(100, Math.round((val / denom) * 1000) / 10) : 0;
      return {
        categoria: cat,
        total: val,
        cantidad: conteoPorCat[cat] || 0,
        porcentaje: pct,
        porcentaje_barra: barPct,
        limite: lim,
        excedido: lim > 0 && val > lim
      };
    }).sort((a, b) => b.total - a.total);
    categorias.forEach((c, idx) => { c.ranking = idx + 1; });

    const mayor = categorias[0] && categorias[0].total > 0 ? categorias[0] : null;
    const excedidas = categorias.filter((c) => c.excedido).map((c) => c.categoria);

    return {
      periodo,
      total_ingresos: totalIngresos,
      total_gastos: totalGastos,
      total_pendiente: totalPendiente,
      total_capital_pagado_historico: totalCapHist,
      interes_pagado: interesMostrado,
      interes_pagado_historico: totalIntHist,
      balance_neto: balanceNeto,
      pct_gastado: pctGastado,
      ahorro_potencial_30: round2(totalGastos * 0.30),
      mayor_fuga_categoria: mayor ? mayor.categoria : 'Ninguna',
      mayor_fuga_monto: mayor ? mayor.total : 0,
      meta_ahorro: metaAhorro,
      meta_ahorro_pct: metaPct,
      cantidad_cuentas_activas: cuentasActivas.length,
      cuentas_vencidas: cuentasVencidas,
      categorias,
      categorias_excedidas: excedidas,
      cuentas,
      cuentas_activas: cuentasActivas,
      presupuestos
    };
  }

  // ---------------- AUTH MULTI-USUARIO (CON SOPORTE OFFLINE POR USUARIO) ----------------
  function setAuthMode(mode) {
    state.authMode = mode === 'register' ? 'register' : 'login';
    const isReg = state.authMode === 'register';
    $('tab-auth-login').classList.toggle('active', !isReg);
    $('tab-auth-register').classList.toggle('active', isReg);
    $('auth-nombre-wrap').classList.toggle('hidden', !isReg);
    $('auth-nombre').required = isReg;
    $('auth-password').autocomplete = isReg ? 'new-password' : 'current-password';
    $('btn-auth-submit').textContent = isReg ? 'Crear cuenta y entrar' : 'Iniciar sesión';
    $('auth-error').textContent = '';
  }

  function actualizarBadgeUsuario() {
    const el = $('user-badge');
    if (!el) return;
    if (state.user) {
      el.textContent = `${state.user.nombre} (${state.user.email})`;
    } else {
      el.textContent = '';
    }
  }

  function cargarStorageDeUsuario(user) {
    state.user = user;
    saveJson(USER_KEY, user);
    state.db = loadJson(localDbKey(user.id), defaultLocalDB());
    state.queue = loadJson(syncQueueKey(user.id), []);
    actualizarBadgeUsuario();
  }

  function logoutToAuth(msg = '') {
    state.token = '';
    localStorage.removeItem(TOKEN_KEY);
    $('auth-password').value = '';
    $('auth-error').textContent = msg;
    $('app-shell').classList.add('hidden');
    $('screen-auth').classList.remove('hidden');
  }

  function entrarAlApp(intentarSync) {
    $('auth-password').value = '';
    $('auth-error').textContent = '';
    $('screen-auth').classList.add('hidden');
    $('app-shell').classList.remove('hidden');
    actualizarBadgeUsuario();
    renderDesdeLocal();
    mostrarMenuInicio();
    actualizarIndicadorSync();
    if (intentarSync) sincronizarTodo(false);
  }

  $('tab-auth-login').addEventListener('click', () => setAuthMode('login'));
  $('tab-auth-register').addEventListener('click', () => setAuthMode('register'));

  $('form-auth').addEventListener('submit', async (e) => {
    e.preventDefault();
    const isReg = state.authMode === 'register';
    const nombre = $('auth-nombre').value.trim();
    const email = $('auth-email').value.trim().toLowerCase();
    const password = $('auth-password').value;

    if (isReg && nombre.length < 2) {
      $('auth-error').textContent = 'Escribe tu nombre (mínimo 2 caracteres).';
      return;
    }
    if (!email || !email.includes('@')) {
      $('auth-error').textContent = 'Ingresa un correo electrónico válido.';
      return;
    }
    if (password.length < 6) {
      $('auth-error').textContent = 'La contraseña debe tener al menos 6 caracteres.';
      return;
    }

    $('auth-error').textContent = isReg ? 'Creando cuenta...' : 'Verificando...';
    const credHash = await hashPin(`${email}::${password}`);

    if (navigator.onLine) {
      try {
        const res = await apiFetch(isReg ? 'register' : 'login', {
          method: 'POST',
          body: isReg ? { nombre, email, password } : { email, password }
        });
        state.token = res.token;
        localStorage.setItem(TOKEN_KEY, res.token);
        cargarStorageDeUsuario(res.user);

        const creds = loadJson(OFFLINE_CREDS_KEY, {});
        creds[email] = { hash: credHash, user: res.user };
        saveJson(OFFLINE_CREDS_KEY, creds);

        entrarAlApp(true);
        return;
      } catch (err) {
        if (!err.isNetworkError) {
          $('auth-error').textContent = err.message || 'No se pudo iniciar sesión.';
          return;
        }
      }
    }

    if (isReg) {
      $('auth-error').textContent = 'Necesitas conexión a internet para crear una cuenta nueva.';
      return;
    }

    // Modo sin internet: validar contra credenciales guardadas localmente en este dispositivo
    const creds = loadJson(OFFLINE_CREDS_KEY, {});
    const saved = creds[email];
    if (saved && saved.hash === credHash && saved.user) {
      cargarStorageDeUsuario(saved.user);
      entrarAlApp(false);
      return;
    }

    $('auth-error').textContent = saved
      ? 'Contraseña incorrecta.'
      : 'Sin internet: debes iniciar sesión al menos una vez con conexión en este dispositivo.';
  });

  // ---------------- NAVEGACIÓN ----------------
  function setActiveView(viewId) {
    document.querySelectorAll('.view').forEach((v) => v.classList.remove('active'));
    const target = $(viewId);
    if (target) {
      target.classList.remove('active');
      void target.offsetWidth;
      target.classList.add('active');
    }
  }

  function mostrarMenuInicio() {
    state.area = 'menu';
    state.subIng = 'submenu';
    state.subGas = 'submenu';
    state.subCue = 'submenu';
    $('bottom-nav').classList.add('hidden');
    setActiveView('view-menu');
  }

  function abrirArea(area) {
    state.area = area;
    $('bottom-nav').classList.remove('hidden');
    setActiveView(`view-${area}`);

    if (area === 'ingresos') mostrarSubIng('submenu');
    else if (area === 'gastos') mostrarSubGas('submenu');
    else if (area === 'cuentas') mostrarSubCue('submenu');

    renderDesdeLocal();
  }

  function mostrarSubIng(sub) {
    state.subIng = sub;
    $('ing-submenu').classList.toggle('hidden', sub !== 'submenu');
    $('ing-categorias').classList.toggle('hidden', sub !== 'categorias');
    $('ing-registrar').classList.toggle('hidden', sub !== 'registrar');
    $('ing-historial').classList.toggle('hidden', sub !== 'historial');
    if (sub === 'registrar') {
      $('badge-ing-cat').textContent = state.catIng;
      if ($('ing-fecha-auto').checked) {
        $('ing-fecha').value = hoyIso();
        $('ing-fecha').disabled = true;
      }
      setTimeout(() => $('ing-concepto').focus(), 60);
    }
    if (sub === 'historial') renderListaIngresos();
  }

  function mostrarSubGas(sub) {
    state.subGas = sub;
    $('gas-submenu').classList.toggle('hidden', sub !== 'submenu');
    $('gas-categorias').classList.toggle('hidden', sub !== 'categorias');
    $('gas-registrar').classList.toggle('hidden', sub !== 'registrar');
    $('gas-historial').classList.toggle('hidden', sub !== 'historial');
    if (sub === 'registrar') {
      $('badge-gas-cat').textContent = state.catGas;
      if ($('gas-fecha-auto').checked) {
        $('gas-fecha').value = hoyIso();
        $('gas-fecha').disabled = true;
      }
      setTimeout(() => $('gas-desc').focus(), 60);
    }
    if (sub === 'historial') renderListaGastos();
  }

  function mostrarSubCue(sub) {
    state.subCue = sub;
    $('cue-submenu').classList.toggle('hidden', sub !== 'submenu');
    $('cue-tipo').classList.toggle('hidden', sub !== 'tipo');
    $('cue-registrar').classList.toggle('hidden', sub !== 'registrar');
    $('cue-historial').classList.toggle('hidden', sub !== 'historial');
    if (sub === 'registrar') {
      const esPersona = state.tipoCue === 'Persona';
      $('badge-cue-tipo').textContent = state.tipoCue.toUpperCase();
      $('lbl-cue-acreedor').textContent = esPersona
        ? 'Nombre de la Persona (ej. Juan Pérez, Hermano)'
        : 'Nombre de la Entidad (ej. Banco BCP, Tarjeta CMR, Internet)';
      if ($('cue-fecha-auto').checked) {
        $('cue-inicio').value = hoyIso();
        $('cue-inicio').disabled = true;
      }
      if (!$('cue-venc').value) $('cue-venc').value = hoyIso(30);
      actualizarEstimadoCuenta();
      setTimeout(() => $('cue-acreedor').focus(), 60);
    }
    if (sub === 'historial') renderListaCuentas();
  }

  function regresarAtras() {
    if (state.area === 'ingresos') {
      if (state.subIng === 'registrar') return mostrarSubIng('categorias');
      if (state.subIng === 'categorias' || state.subIng === 'historial') return mostrarSubIng('submenu');
    }
    if (state.area === 'gastos') {
      if (state.subGas === 'registrar') return mostrarSubGas('categorias');
      if (state.subGas === 'categorias' || state.subGas === 'historial') return mostrarSubGas('submenu');
    }
    if (state.area === 'cuentas') {
      if (state.subCue === 'registrar') return mostrarSubCue('tipo');
      if (state.subCue === 'tipo' || state.subCue === 'historial') return mostrarSubCue('submenu');
    }
    mostrarMenuInicio();
  }

  $('btn-back').addEventListener('click', regresarAtras);
  $('sync-pill').addEventListener('click', () => sincronizarTodo(true));
  $('btn-sync-now').addEventListener('click', () => sincronizarTodo(true));

  document.querySelectorAll('.menu-tile').forEach((tile) => {
    tile.addEventListener('click', () => abrirArea(tile.dataset.open));
  });

  $('tile-ing-registrar').addEventListener('click', () => mostrarSubIng('categorias'));
  $('tile-ing-historial').addEventListener('click', () => mostrarSubIng('historial'));
  $('btn-ing-ir-reg').addEventListener('click', () => mostrarSubIng('categorias'));

  $('tile-gas-registrar').addEventListener('click', () => mostrarSubGas('categorias'));
  $('tile-gas-historial').addEventListener('click', () => mostrarSubGas('historial'));
  $('btn-gas-ir-reg').addEventListener('click', () => mostrarSubGas('categorias'));

  $('tile-cue-registrar').addEventListener('click', () => mostrarSubCue('tipo'));
  $('tile-cue-historial').addEventListener('click', () => mostrarSubCue('historial'));
  $('btn-cue-ir-reg').addEventListener('click', () => mostrarSubCue('tipo'));

  document.querySelectorAll('[data-ing-cat]').forEach((btn) => {
    btn.addEventListener('click', () => {
      state.catIng = btn.dataset.ingCat;
      $('ing-concepto').value = '';
      $('ing-monto').value = '';
      $('ing-notas').value = '';
      mostrarSubIng('registrar');
    });
  });

  document.querySelectorAll('[data-gas-cat]').forEach((btn) => {
    btn.addEventListener('click', () => {
      state.catGas = btn.dataset.gasCat;
      $('gas-desc').value = '';
      $('gas-monto').value = '';
      mostrarSubGas('registrar');
    });
  });

  document.querySelectorAll('[data-cue-tipo]').forEach((btn) => {
    btn.addEventListener('click', () => {
      state.tipoCue = btn.dataset.cueTipo;
      $('cue-acreedor').value = '';
      $('cue-desc').value = '';
      $('cue-monto').value = '';
      $('cue-tasa').value = '0';
      $('cue-cuotas').value = '1';
      $('cue-int-ini').value = '0';
      $('cue-venc').value = hoyIso(30);
      mostrarSubCue('registrar');
    });
  });

  function bindAutoDate(checkId, inputId) {
    $(checkId).addEventListener('change', () => {
      const checked = $(checkId).checked;
      $(inputId).disabled = checked;
      if (checked) $(inputId).value = hoyIso();
      else $(inputId).focus();
    });
  }
  bindAutoDate('ing-fecha-auto', 'ing-fecha');
  bindAutoDate('gas-fecha-auto', 'gas-fecha');
  bindAutoDate('cue-fecha-auto', 'cue-inicio');

  document.querySelectorAll('[data-days]').forEach((btn) => {
    btn.addEventListener('click', () => {
      $('cue-venc').value = hoyIso(Number(btn.dataset.days) || 30);
    });
  });

  function actualizarEstimadoCuenta() {
    const monto = parseFloat($('cue-monto').value) || 0;
    const tasa = parseFloat($('cue-tasa').value) || 0;
    const cuotas = Math.max(1, parseInt($('cue-cuotas').value, 10) || 1);
    const intMes = monto * (tasa / 100);
    const cuotaAprox = monto > 0 ? (monto / cuotas) + intMes : 0;
    $('cue-estimado').textContent = `Cuota aprox.: ${fmtSoles(cuotaAprox)} • Interés/mes aprox.: ${fmtSoles(intMes)}`;
  }
  ['cue-monto', 'cue-tasa', 'cue-cuotas'].forEach((id) => $(id).addEventListener('input', actualizarEstimadoCuenta));

  // ---------------- ALERTA PANTALLA COMPLETA VERDE ANIMADA ----------------
  function mostrarAlertaVerde(tipo, textoBtnOtro, detalle, subtitulo) {
    state.ultimoGuardado = tipo;
    $('btn-sig-otro').textContent = textoBtnOtro;
    $('overlay-detalle').textContent = detalle;
    $('txt-sig-sub').textContent = navigator.onLine
      ? subtitulo
      : `${subtitulo} (Guardado en tu celular — se subirá al volver internet)`;
    state.overlayShownAt = Date.now();

    const ov = $('overlay-guardado');
    ov.classList.remove('hidden', 'play');
    void ov.offsetWidth;
    ov.classList.add('play');
  }

  function avanzarDesdeAlertaVerde() {
    const ov = $('overlay-guardado');
    if (ov.classList.contains('hidden')) return;
    if (Date.now() - state.overlayShownAt < 200) return;

    ov.classList.add('hidden');
    ov.classList.remove('play');
    $('overlay-siguiente').classList.remove('hidden');
  }

  $('overlay-guardado').addEventListener('click', avanzarDesdeAlertaVerde);

  $('btn-sig-otro').addEventListener('click', () => {
    $('overlay-siguiente').classList.add('hidden');
    if (state.ultimoGuardado === 'ingreso') mostrarSubIng('categorias');
    else if (state.ultimoGuardado === 'cuenta') mostrarSubCue('tipo');
    else mostrarSubGas('categorias');
  });

  $('btn-sig-historial').addEventListener('click', () => {
    $('overlay-siguiente').classList.add('hidden');
    if (state.ultimoGuardado === 'ingreso') mostrarSubIng('historial');
    else if (state.ultimoGuardado === 'cuenta') mostrarSubCue('historial');
    else mostrarSubGas('historial');
  });

  document.addEventListener('keydown', (e) => {
    if (!$('screen-pin').classList.contains('hidden')) {
      if (e.key >= '0' && e.key <= '9' && state.pinInput.length < 12) {
        state.pinInput += e.key;
        renderPinDots();
      } else if (e.key === 'Backspace') {
        state.pinInput = state.pinInput.slice(0, -1);
        renderPinDots();
      } else if (e.key === 'Enter') {
        intentarLogin();
      }
      return;
    }

    if (!$('overlay-guardado').classList.contains('hidden')) {
      e.preventDefault();
      avanzarDesdeAlertaVerde();
      return;
    }

    if (e.key === 'Escape') {
      if (!$('modal-generic').classList.contains('hidden')) cerrarModal();
      else if ($('overlay-siguiente').classList.contains('hidden') && state.area !== 'menu') regresarAtras();
    }
  });

  // ---------------- GUARDAR REGISTROS (LOCAL INSTANTÁNEO + COLA SYNC) ----------------
  $('form-ingreso').addEventListener('submit', (e) => {
    e.preventDefault();
    const fecha = $('ing-fecha-auto').checked ? hoyIso() : $('ing-fecha').value;
    const concepto = $('ing-concepto').value.trim() || `Ingreso de ${state.catIng}`;
    const monto = round2(parseFloat($('ing-monto').value));
    const notas = $('ing-notas').value.trim();
    if (!(monto > 0)) return alert('Ingresa un monto mayor a 0.');

    const tempId = -Date.now();
    const item = { id: tempId, fecha, categoria: state.catIng, concepto, monto, notas };
    state.db.ingresos.unshift(item);
    encolarOperacion({
      action: 'ingresos',
      method: 'POST',
      tempId,
      body: { fecha, categoria: state.catIng, concepto, monto, notas }
    });

    renderDesdeLocal();
    mostrarAlertaVerde(
      'ingreso',
      '+ Registrar otro ingreso',
      `${state.catIng} • ${concepto} • ${fmtSoles(monto)}`,
      `Se guardó ${fmtSoles(monto)} en '${state.catIng}'.`
    );
    sincronizarTodo(false);
  });

  $('form-gasto').addEventListener('submit', (e) => {
    e.preventDefault();
    const fecha = $('gas-fecha-auto').checked ? hoyIso() : $('gas-fecha').value;
    const descripcion = $('gas-desc').value.trim() || `Gasto en ${state.catGas}`;
    const monto = round2(parseFloat($('gas-monto').value));
    const es_fuga = $('gas-es-fuga').checked;
    if (!(monto > 0)) return alert('Ingresa un monto mayor a 0.');

    const tempId = -Date.now();
    const item = { id: tempId, fecha, categoria: state.catGas, descripcion, monto, es_fuga };
    state.db.gastos.unshift(item);
    encolarOperacion({
      action: 'gastos',
      method: 'POST',
      tempId,
      body: { fecha, categoria: state.catGas, descripcion, monto, es_fuga }
    });

    renderDesdeLocal();
    mostrarAlertaVerde(
      'gasto',
      '+ Registrar otro gasto',
      `${state.catGas} • ${descripcion} • ${fmtSoles(monto)}`,
      `Se guardó ${fmtSoles(monto)} en '${state.catGas}'.`
    );
    sincronizarTodo(false);
  });

  $('form-cuenta').addEventListener('submit', (e) => {
    e.preventDefault();
    const acreedor = $('cue-acreedor').value.trim();
    const descripcion = $('cue-desc').value.trim();
    const monto_original = round2(parseFloat($('cue-monto').value));
    const tasa_interes = round2(parseFloat($('cue-tasa').value) || 0);
    const fecha_inicio = $('cue-fecha-auto').checked ? hoyIso() : $('cue-inicio').value;
    const fecha_vencimiento = $('cue-venc').value;
    const plazo_cuotas = Math.max(1, parseInt($('cue-cuotas').value, 10) || 1);
    const interes_inicial = round2(parseFloat($('cue-int-ini').value) || 0);
    if (!acreedor || !(monto_original > 0)) return alert('Completa el nombre y el monto capital.');

    const tempId = -Date.now();
    const cuenta = enrichCuentaLocal({
      id: tempId,
      tipo_acreedor: state.tipoCue,
      acreedor,
      descripcion,
      monto_original,
      tasa_interes,
      fecha_inicio,
      fecha_vencimiento,
      plazo_cuotas,
      cuotas_pagadas: 0,
      capital_pagado: 0,
      interes_pagado: interes_inicial,
      estado: 'Pendiente'
    });
    state.db.cuentas.unshift(cuenta);
    if (interes_inicial > 0) {
      state.db.pagos.unshift({
        id: tempId - 1,
        cuenta_id: tempId,
        acreedor,
        fecha: fecha_inicio,
        monto_capital: 0,
        monto_interes: interes_inicial,
        total: interes_inicial,
        notas: 'Interés inicial registrado'
      });
    }

    encolarOperacion({
      action: 'cuentas',
      method: 'POST',
      tempId,
      body: {
        tipo_acreedor: state.tipoCue,
        acreedor,
        descripcion,
        monto_original,
        tasa_interes,
        fecha_inicio,
        fecha_vencimiento,
        plazo_cuotas,
        interes_inicial
      }
    });

    renderDesdeLocal();
    mostrarAlertaVerde(
      'cuenta',
      '+ Registrar otra cuenta',
      `${state.tipoCue} • ${acreedor} • ${fmtSoles(monto_original)}`,
      `Cuenta con '${acreedor}' (${fmtSoles(monto_original)}) guardada.`
    );
    sincronizarTodo(false);
  });

  // ---------------- RENDERIZADO 100% LOCAL ----------------
  function renderDesdeLocal() {
    const r = computeResumenLocal(state.periodo);
    state.resumen = r;
    renderResumen(r);
    if (state.area === 'ingresos' && state.subIng === 'historial') renderListaIngresos();
    if (state.area === 'gastos' && state.subGas === 'historial') renderListaGastos();
    if (state.area === 'cuentas' && state.subCue === 'historial') renderListaCuentas();
  }

  function renderResumen(r) {
    $('menu-resumen-val').textContent = fmtSoles(r.balance_neto);
    $('menu-ingresos-val').textContent = fmtSoles(r.total_ingresos);
    $('menu-gastos-val').textContent = fmtSoles(r.total_gastos);
    $('menu-cuentas-val').textContent = fmtSoles(r.total_pendiente);

    $('sub-ing-total').textContent = fmtSoles(r.total_ingresos);
    $('sub-gas-total').textContent = fmtSoles(r.total_gastos);
    $('sub-cue-total').textContent = fmtSoles(r.total_pendiente);

    $('kpi-ingresos').textContent = fmtSoles(r.total_ingresos);
    $('kpi-gastos').textContent = fmtSoles(r.total_gastos);
    $('kpi-gastos-sub').textContent = `${r.pct_gastado}% de tus ingresos`;
    $('kpi-pendiente').textContent = fmtSoles(r.total_pendiente);
    $('kpi-pendiente-sub').textContent = `${r.cantidad_cuentas_activas} activas (${r.cuentas_vencidas} vencidas)`;
    $('kpi-interes').textContent = fmtSoles(r.interes_pagado);
    $('kpi-interes-sub').textContent = `Histórico: ${fmtSoles(r.interes_pagado_historico)}`;
    $('kpi-balance').textContent = fmtSoles(r.balance_neto);
    $('kpi-balance-sub').textContent = r.meta_ahorro > 0
      ? `Meta ${fmtSoles(r.meta_ahorro)} (${r.meta_ahorro_pct}%)`
      : 'Ingresos - gastos - pagos';

    const catMap = {};
    r.categorias.forEach((c) => { catMap[c.categoria] = c.total; });
    $('mini-pasajes').textContent = fmtSoles(catMap['Pasajes'] || 0);
    $('mini-comida').textContent = fmtSoles(catMap['Comida rápida'] || 0);
    $('mini-bebidas').textContent = fmtSoles(catMap['Bebidas'] || 0);
    $('mini-galletas').textContent = fmtSoles(catMap['Galletas'] || 0);
    $('mini-compras').textContent = fmtSoles(catMap['Compras'] || 0);

    renderDonutSvg(r.categorias, r.total_gastos);

    if (r.total_gastos <= 0) {
      $('diag-1').textContent = 'Aún no registras gastos en este período.';
      $('diag-2').textContent = 'Usa "Dinero Perdido / Gastos" o "Cargar Ejemplo".';
    } else {
      $('diag-1').textContent = `Tu mayor fuga está en '${r.mayor_fuga_categoria}' (${fmtSoles(r.mayor_fuga_monto)}).`;
      $('diag-2').textContent = r.categorias_excedidas.length > 0
        ? `Alerta: excediste tu límite en ${r.categorias_excedidas.join(', ')}. Reduciendo 30% ahorrarías ${fmtSoles(r.ahorro_potencial_30)}.`
        : `Si reduces tus fugas en 30% ahorrarías ${fmtSoles(r.ahorro_potencial_30)} extra.`;
    }

    $('lista-fugas').innerHTML = r.categorias.map((c) => {
      const col = c.excedido ? '#000000' : (CAT_COLORS[c.categoria] || '#525252');
      const limTxt = c.limite > 0
        ? (c.excedido ? `Límite ${fmtSoles(c.limite)} — EXCEDIDO (+${fmtSoles(c.total - c.limite)})` : `Límite ${fmtSoles(c.limite)}`)
        : 'Sin límite configurado';
      return `
        <div class="fuga-row">
          <div class="fuga-head">
            <span><strong>#${c.ranking} ${esc(c.categoria)}</strong> <small class="muted">(${c.cantidad})</small></span>
            <span><strong>${fmtSoles(c.total)}</strong> <small class="muted">(${c.porcentaje}%)</small></span>
          </div>
          <div class="prog-track"><div class="prog-fill" style="width:${c.porcentaje_barra}%;background:${col}"></div></div>
          <small class="muted">${esc(limTxt)}</small>
        </div>`;
    }).join('');

    const stackTotal = r.total_capital_pagado_historico + r.total_pendiente + r.interes_pagado_historico;
    if (stackTotal > 0) {
      const pCap = (r.total_capital_pagado_historico / stackTotal) * 100;
      const pPen = (r.total_pendiente / stackTotal) * 100;
      const pInt = (r.interes_pagado_historico / stackTotal) * 100;
      $('txt-proporcion-deuda').textContent = `Capital ${Math.round(pCap)}% • Pendiente ${Math.round(pPen)}% • Interés ${Math.round(pInt)}%`;
      $('barra-deuda').innerHTML = `
        <div style="width:${pCap}%;background:#111111"></div>
        <div style="width:${pPen}%;background:#737373"></div>
        <div style="width:${pInt}%;background:#BDBDBD"></div>`;
    } else {
      $('txt-proporcion-deuda').textContent = 'Sin deudas registradas';
      $('barra-deuda').innerHTML = '';
    }

    if (r.cuentas_activas.length === 0) {
      $('lista-cuentas-dash').innerHTML = '<p class="muted" style="grid-column:1/-1;text-align:center;">No tienes cuentas pendientes activas.</p>';
    } else {
      $('lista-cuentas-dash').innerHTML = r.cuentas_activas.map((c) => `
        <div class="cuenta-mini-card">
          <div class="toolbar-row" style="margin-bottom:6px;">
            <strong>${esc(c.acreedor)} <small class="muted">(${esc(c.tipo_acreedor)})</small></strong>
            <span class="badge-urg urg-${c.urgencia}">${esc(c.estado_tiempo)}</span>
          </div>
          <div class="rec-meta" style="margin-bottom:8px;">
            Saldo: <strong>${fmtSoles(c.saldo_pendiente)}</strong> • Interés: ${fmtSoles(c.interes_pagado)} • Cuotas: ${c.cuotas_pagadas}/${c.plazo_cuotas}
          </div>
          <div class="prog-track"><div class="prog-fill" style="width:${c.progreso_pct}%;background:#111111"></div></div>
        </div>`).join('');
    }

    $('banner-resumen-cuentas').textContent =
      `Saldo pendiente: ${fmtSoles(r.total_pendiente)} • Interés pagado histórico: ${fmtSoles(r.interes_pagado_historico)} • Activas: ${r.cantidad_cuentas_activas}`;
  }

  function renderDonutSvg(categorias, total) {
    const size = 210, cx = 105, cy = 105, r = 74, circ = 2 * Math.PI * r;
    let offset = 0;
    let circles = `<circle cx="${cx}" cy="${cy}" r="${r}" fill="none" stroke="#EAEAEA" stroke-width="28"/>`;
    if (total > 0) {
      categorias.filter((c) => c.total > 0).forEach((c) => {
        const frac = c.total / total;
        const len = frac * circ;
        const col = CAT_COLORS[c.categoria] || '#525252';
        circles += `<circle cx="${cx}" cy="${cy}" r="${r}" fill="none" stroke="${col}" stroke-width="28"
          stroke-dasharray="${len} ${circ - len}" stroke-dashoffset="${-offset}" transform="rotate(-90 ${cx} ${cy})"/>`;
        offset += len;
      });
    }
    $('donut-container').innerHTML = `
      <svg width="${size}" height="${size}" viewBox="0 0 ${size} ${size}">
        ${circles}
        <text x="${cx}" y="${cy - 8}" text-anchor="middle" fill="#525252" font-size="11.5">Total Perdido</text>
        <text x="${cx}" y="${cy + 14}" text-anchor="middle" fill="#111111" font-size="17" font-weight="800">${esc(fmtSoles(total))}</text>
      </svg>`;
  }

  function renderListaIngresos() {
    const items = (state.db.ingresos || [])
      .filter((i) => pasaFiltroPeriodo(i.fecha, state.periodo))
      .sort((a, b) => String(b.fecha).localeCompare(String(a.fecha)) || b.id - a.id);
    const box = $('lista-ingresos');
    if (items.length === 0) {
      box.innerHTML = '<p class="muted" style="text-align:center;">No hay ingresos registrados en este período.</p>';
      return;
    }
    box.innerHTML = items.map((i) => `
      <div class="rec-item">
        <div class="rec-main">
          <div class="rec-title">${esc(i.concepto)}${i.id < 0 ? ' <small class="muted">(pendiente sync)</small>' : ''}</div>
          <div class="rec-meta">${esc(i.fecha)} • ${esc(i.categoria)}${i.notas ? ' • ' + esc(i.notas) : ''}</div>
        </div>
        <div class="rec-right">
          <span class="rec-amount">${fmtSoles(i.monto)}</span>
          <button class="btn btn-outline btn-xs" data-edit-ing="${i.id}">Editar</button>
          <button class="btn btn-dark btn-xs" data-del-ing="${i.id}">Eliminar</button>
        </div>
      </div>`).join('');

    box.querySelectorAll('[data-del-ing]').forEach((b) => {
      b.addEventListener('click', () => {
        if (!confirm('¿Eliminar este ingreso?')) return;
        const id = Number(b.dataset.delIng);
        state.db.ingresos = state.db.ingresos.filter((x) => x.id !== id);
        encolarOperacion({ action: 'ingresos', method: 'DELETE', params: { id: String(id) } });
        renderDesdeLocal();
        sincronizarTodo(false);
      });
    });
    box.querySelectorAll('[data-edit-ing]').forEach((b) => {
      b.addEventListener('click', () => abrirModalEditarIngreso(Number(b.dataset.editIng)));
    });
  }

  function renderListaGastos() {
    const cat = $('sel-gas-filtro').value;
    const items = (state.db.gastos || [])
      .filter((g) => pasaFiltroPeriodo(g.fecha, state.periodo) && (cat === 'Todas' || g.categoria === cat))
      .sort((a, b) => String(b.fecha).localeCompare(String(a.fecha)) || b.id - a.id);
    const box = $('lista-gastos');
    if (items.length === 0) {
      box.innerHTML = '<p class="muted" style="text-align:center;">No hay gastos registrados para este filtro.</p>';
      return;
    }
    box.innerHTML = items.map((g) => `
      <div class="rec-item">
        <div class="rec-main">
          <div class="rec-title">${esc(g.descripcion)}${g.id < 0 ? ' <small class="muted">(pendiente sync)</small>' : ''}</div>
          <div class="rec-meta">${esc(g.fecha)} • <strong>${esc(g.categoria)}</strong> • ${g.es_fuga ? 'Fuga' : 'Normal'}</div>
        </div>
        <div class="rec-right">
          <span class="rec-amount">${fmtSoles(g.monto)}</span>
          <button class="btn btn-outline btn-xs" data-edit-gas="${g.id}">Editar</button>
          <button class="btn btn-dark btn-xs" data-del-gas="${g.id}">Eliminar</button>
        </div>
      </div>`).join('');

    box.querySelectorAll('[data-del-gas]').forEach((b) => {
      b.addEventListener('click', () => {
        if (!confirm('¿Eliminar este gasto?')) return;
        const id = Number(b.dataset.delGas);
        state.db.gastos = state.db.gastos.filter((x) => x.id !== id);
        encolarOperacion({ action: 'gastos', method: 'DELETE', params: { id: String(id) } });
        renderDesdeLocal();
        sincronizarTodo(false);
      });
    });
    box.querySelectorAll('[data-edit-gas]').forEach((b) => {
      b.addEventListener('click', () => abrirModalEditarGasto(Number(b.dataset.editGas)));
    });
  }

  function renderListaCuentas() {
    const cuentas = (state.resumen && state.resumen.cuentas) || [];
    const pagos = (state.db.pagos || []).slice().sort((a, b) => String(b.fecha).localeCompare(String(a.fecha)));

    const box = $('lista-cuentas');
    if (cuentas.length === 0) {
      box.innerHTML = '<p class="muted" style="text-align:center;">No hay cuentas pendientes registradas.</p>';
    } else {
      box.innerHTML = cuentas.map((c) => `
        <div class="rec-item">
          <div class="rec-main">
            <div class="rec-title">${esc(c.acreedor)} <small class="muted">(${esc(c.tipo_acreedor)})${c.id < 0 ? ' • pendiente sync' : ''}</small></div>
            <div class="rec-meta">
              Original: ${fmtSoles(c.monto_original)} • Saldo: <strong>${fmtSoles(c.saldo_pendiente)}</strong> • Int. Pagado: ${fmtSoles(c.interes_pagado)}
            </div>
            <div class="rec-meta">Vence: ${esc(c.fecha_vencimiento)} • Cuotas: ${c.cuotas_pagadas}/${c.plazo_cuotas} • Tasa: ${c.tasa_interes}% • ${esc(c.estado)}</div>
          </div>
          <div class="rec-right">
            <span class="badge-urg urg-${c.urgencia}">${esc(c.estado_tiempo)}</span>
            <button class="btn btn-dark btn-xs" data-pago-cue="${c.id}">Pagar</button>
            <button class="btn btn-outline btn-xs" data-edit-cue="${c.id}">Editar</button>
            <button class="btn btn-outline btn-xs" data-del-cue="${c.id}">Eliminar</button>
          </div>
        </div>`).join('');

      box.querySelectorAll('[data-pago-cue]').forEach((b) => {
        b.addEventListener('click', () => abrirModalPagoCuenta(Number(b.dataset.pagoCue)));
      });
      box.querySelectorAll('[data-edit-cue]').forEach((b) => {
        b.addEventListener('click', () => abrirModalEditarCuenta(Number(b.dataset.editCue)));
      });
      box.querySelectorAll('[data-del-cue]').forEach((b) => {
        b.addEventListener('click', () => {
          if (!confirm('¿Eliminar esta cuenta y su historial de pagos?')) return;
          const id = Number(b.dataset.delCue);
          state.db.cuentas = state.db.cuentas.filter((x) => x.id !== id);
          state.db.pagos = state.db.pagos.filter((p) => p.cuenta_id !== id);
          encolarOperacion({ action: 'cuentas', method: 'DELETE', params: { id: String(id) } });
          renderDesdeLocal();
          sincronizarTodo(false);
        });
      });
    }

    const pBox = $('lista-pagos');
    if (pagos.length === 0) {
      pBox.innerHTML = '<p class="muted" style="text-align:center;">Aún no registras pagos a cuentas.</p>';
    } else {
      pBox.innerHTML = pagos.map((p) => `
        <div class="rec-item">
          <div class="rec-main">
            <div class="rec-title">${esc(p.acreedor)}</div>
            <div class="rec-meta">${esc(p.fecha)} • Capital: ${fmtSoles(p.monto_capital)} • Interés: ${fmtSoles(p.monto_interes)}${p.notas ? ' • ' + esc(p.notas) : ''}</div>
          </div>
          <span class="rec-amount">${fmtSoles(round2(Number(p.monto_capital) + Number(p.monto_interes)))}</span>
        </div>`).join('');
    }
  }

  // ---------------- MODALES (FUNCIONAN OFFLINE + SYNC) ----------------
  function abrirModal(titulo, html) {
    $('modal-title').textContent = titulo;
    $('modal-body').innerHTML = html;
    $('modal-generic').classList.remove('hidden');
  }
  function cerrarModal() { $('modal-generic').classList.add('hidden'); }
  $('btn-modal-close').addEventListener('click', cerrarModal);

  function abrirModalPagoCuenta(cuentaId) {
    const c = (state.resumen?.cuentas || []).find((x) => x.id === cuentaId);
    if (!c) return;
    const cuotasRest = Math.max(1, c.plazo_cuotas - c.cuotas_pagadas);
    const capSug = (c.saldo_pendiente / cuotasRest).toFixed(2);
    const intSug = (c.saldo_pendiente * (c.tasa_interes / 100)).toFixed(2);

    abrirModal(`Pago a: ${c.acreedor}`, `
      <p class="muted" style="margin:0 0 10px;">Saldo pendiente: <strong>${fmtSoles(c.saldo_pendiente)}</strong> • Tasa: ${c.tasa_interes}%</p>
      <form id="m-form-pago">
        <label class="field-label">Fecha de pago</label>
        <input id="mp-fecha" class="input" type="date" value="${hoyIso()}" required>
        <div class="two-cols">
          <div><label class="field-label">Capital (S/)</label><input id="mp-cap" class="input" type="number" step="0.01" min="0" value="${capSug}"></div>
          <div><label class="field-label">Interés Pagado (S/)</label><input id="mp-int" class="input" type="number" step="0.01" min="0" value="${intSug}"></div>
        </div>
        <label class="field-label">Próxima fecha de vencimiento</label>
        <div style="display:flex;gap:8px;">
          <input id="mp-venc" class="input" type="date" value="${esc(c.fecha_vencimiento)}">
          <button type="button" id="mp-mas30" class="btn btn-outline btn-sm">+30d</button>
        </div>
        <label class="field-label">Notas</label>
        <input id="mp-notas" class="input" type="text" placeholder="Ej. Cuota 2">
        <label class="check-row"><input id="mp-cuota" type="checkbox" checked> Contar como 1 cuota pagada</label>
        <button type="submit" class="btn btn-dark btn-full btn-lg" style="margin-top:14px;">Confirmar Pago</button>
      </form>`);

    $('mp-mas30').addEventListener('click', () => {
      const base = new Date(($('mp-venc').value || hoyIso()) + 'T12:00:00');
      base.setDate(base.getDate() + 30);
      $('mp-venc').value = base.toISOString().slice(0, 10);
    });

    $('m-form-pago').addEventListener('submit', (e) => {
      e.preventDefault();
      const cap = round2(parseFloat($('mp-cap').value) || 0);
      const inte = round2(parseFloat($('mp-int').value) || 0);
      if (cap <= 0 && inte <= 0) return alert('Ingresa capital o interés mayor a 0.');
      const fecha = $('mp-fecha').value;
      const sumarCuota = $('mp-cuota').checked;
      const notas = $('mp-notas').value.trim();
      const nuevoVenc = $('mp-venc').value;

      const raw = state.db.cuentas.find((x) => x.id === c.id);
      if (raw) {
        raw.capital_pagado = round2(Number(raw.capital_pagado || 0) + cap);
        raw.interes_pagado = round2(Number(raw.interes_pagado || 0) + inte);
        raw.cuotas_pagadas = Math.min(raw.plazo_cuotas, Number(raw.cuotas_pagadas || 0) + (sumarCuota ? 1 : 0));
        if (raw.capital_pagado >= raw.monto_original - 0.009) {
          raw.estado = 'Pagado';
          raw.cuotas_pagadas = raw.plazo_cuotas;
        } else {
          raw.estado = 'Parcial';
        }
        if (nuevoVenc) raw.fecha_vencimiento = nuevoVenc;
      }

      state.db.pagos.unshift({
        id: -Date.now(),
        cuenta_id: c.id,
        acreedor: c.acreedor,
        fecha,
        monto_capital: cap,
        monto_interes: inte,
        total: round2(cap + inte),
        notas
      });

      encolarOperacion({
        action: 'pago_cuenta',
        method: 'POST',
        body: {
          cuenta_id: c.id,
          fecha,
          monto_capital: cap,
          monto_interes: inte,
          sumar_cuota: sumarCuota,
          notas,
          nueva_fecha_vencimiento: nuevoVenc
        }
      });

      cerrarModal();
      renderDesdeLocal();
      sincronizarTodo(false);
    });
  }

  function abrirModalEditarIngreso(id) {
    const i = state.db.ingresos.find((x) => x.id === id);
    if (!i) return;
    const cats = ['Sueldo', 'Trabajo Extra', 'Ventas', 'Freelance', 'Bono', 'Otros'];
    abrirModal(`Editar Ingreso`, `
      <form id="m-edit-ing">
        <label class="field-label">Fecha</label>
        <input id="me-fecha" class="input" type="date" value="${esc(i.fecha)}" required>
        <label class="field-label">Concepto</label>
        <input id="me-con" class="input" type="text" value="${esc(i.concepto)}" required>
        <label class="field-label">Categoría</label>
        <select id="me-cat" class="input">${cats.map((c) => `<option ${c === i.categoria ? 'selected' : ''}>${esc(c)}</option>`).join('')}</select>
        <label class="field-label">Monto (S/)</label>
        <input id="me-mon" class="input" type="number" step="0.01" min="0.01" value="${i.monto}" required>
        <label class="field-label">Notas</label>
        <input id="me-not" class="input" type="text" value="${esc(i.notas)}">
        <button type="submit" class="btn btn-dark btn-full btn-lg" style="margin-top:14px;">Guardar Cambios</button>
      </form>`);
    $('m-edit-ing').addEventListener('submit', (e) => {
      e.preventDefault();
      i.fecha = $('me-fecha').value;
      i.concepto = $('me-con').value.trim();
      i.categoria = $('me-cat').value;
      i.monto = round2(parseFloat($('me-mon').value));
      i.notas = $('me-not').value.trim();
      encolarOperacion({ action: 'ingresos', method: 'PUT', body: { ...i } });
      cerrarModal();
      renderDesdeLocal();
      sincronizarTodo(false);
    });
  }

  function abrirModalEditarGasto(id) {
    const g = state.db.gastos.find((x) => x.id === id);
    if (!g) return;
    abrirModal(`Editar Gasto`, `
      <form id="m-edit-gas">
        <label class="field-label">Fecha</label>
        <input id="mg-fecha" class="input" type="date" value="${esc(g.fecha)}" required>
        <label class="field-label">Categoría</label>
        <select id="mg-cat" class="input">${CATEGORIAS_GASTO.map((c) => `<option ${c === g.categoria ? 'selected' : ''}>${esc(c)}</option>`).join('')}</select>
        <label class="field-label">Descripción</label>
        <input id="mg-desc" class="input" type="text" value="${esc(g.descripcion)}" required>
        <label class="field-label">Monto (S/)</label>
        <input id="mg-mon" class="input" type="number" step="0.01" min="0.01" value="${g.monto}" required>
        <label class="check-row"><input id="mg-fuga" type="checkbox" ${g.es_fuga ? 'checked' : ''}> Dinero perdido / fuga</label>
        <button type="submit" class="btn btn-dark btn-full btn-lg" style="margin-top:14px;">Guardar Cambios</button>
      </form>`);
    $('m-edit-gas').addEventListener('submit', (e) => {
      e.preventDefault();
      g.fecha = $('mg-fecha').value;
      g.categoria = $('mg-cat').value;
      g.descripcion = $('mg-desc').value.trim();
      g.monto = round2(parseFloat($('mg-mon').value));
      g.es_fuga = $('mg-fuga').checked;
      encolarOperacion({ action: 'gastos', method: 'PUT', body: { ...g } });
      cerrarModal();
      renderDesdeLocal();
      sincronizarTodo(false);
    });
  }

  function abrirModalEditarCuenta(id) {
    const c = state.db.cuentas.find((x) => x.id === id);
    if (!c) return;
    abrirModal(`Editar Cuenta`, `
      <form id="m-edit-cue">
        <label class="field-label">Tipo de Acreedor</label>
        <select id="mc-tipo" class="input">
          <option ${c.tipo_acreedor === 'Entidad' ? 'selected' : ''}>Entidad</option>
          <option ${c.tipo_acreedor === 'Persona' ? 'selected' : ''}>Persona</option>
        </select>
        <label class="field-label">Acreedor</label>
        <input id="mc-acr" class="input" type="text" value="${esc(c.acreedor)}" required>
        <label class="field-label">Descripción</label>
        <input id="mc-desc" class="input" type="text" value="${esc(c.descripcion)}">
        <div class="two-cols">
          <div><label class="field-label">Original (S/)</label><input id="mc-mon" class="input" type="number" step="0.01" value="${c.monto_original}" required></div>
          <div><label class="field-label">Tasa (%)</label><input id="mc-tas" class="input" type="number" step="0.01" value="${c.tasa_interes}"></div>
        </div>
        <div class="two-cols">
          <div><label class="field-label">Inicio</label><input id="mc-ini" class="input" type="date" value="${esc(c.fecha_inicio)}" required></div>
          <div><label class="field-label">Vencimiento</label><input id="mc-ven" class="input" type="date" value="${esc(c.fecha_vencimiento)}" required></div>
        </div>
        <label class="field-label">N° de Cuotas</label>
        <input id="mc-cuo" class="input" type="number" min="1" value="${c.plazo_cuotas}">
        <button type="submit" class="btn btn-dark btn-full btn-lg" style="margin-top:14px;">Guardar Cambios</button>
      </form>`);
    $('m-edit-cue').addEventListener('submit', (e) => {
      e.preventDefault();
      c.tipo_acreedor = $('mc-tipo').value;
      c.acreedor = $('mc-acr').value.trim();
      c.descripcion = $('mc-desc').value.trim();
      c.monto_original = round2(parseFloat($('mc-mon').value));
      c.tasa_interes = round2(parseFloat($('mc-tas').value) || 0);
      c.fecha_inicio = $('mc-ini').value;
      c.fecha_vencimiento = $('mc-ven').value;
      c.plazo_cuotas = Math.max(1, parseInt($('mc-cuo').value, 10) || 1);
      encolarOperacion({
        action: 'cuentas',
        method: 'PUT',
        body: {
          id: c.id,
          tipo_acreedor: c.tipo_acreedor,
          acreedor: c.acreedor,
          descripcion: c.descripcion,
          monto_original: c.monto_original,
          tasa_interes: c.tasa_interes,
          fecha_inicio: c.fecha_inicio,
          fecha_vencimiento: c.fecha_vencimiento,
          plazo_cuotas: c.plazo_cuotas
        }
      });
      cerrarModal();
      renderDesdeLocal();
      sincronizarTodo(false);
    });
  }

  $('btn-open-presupuestos').addEventListener('click', () => {
    const p = state.db.presupuestos || {};
    const keys = [...CATEGORIAS_GASTO, 'Meta de Ahorro'];
    abrirModal('Metas y Límites (S/)', `
      <p class="muted" style="margin:0 0 10px;">Define tu tope máximo por categoría (0 = sin límite).</p>
      <form id="m-form-pres">
        ${keys.map((k) => `
          <label class="field-label">${esc(k === 'Meta de Ahorro' ? 'Meta de Ahorro (S/)' : 'Límite ' + k + ' (S/)')}</label>
          <input class="input mp-lim" data-key="${esc(k)}" type="number" step="0.01" min="0" value="${Number(p[k] || 0).toFixed(2)}">
        `).join('')}
        <button type="submit" class="btn btn-dark btn-full btn-lg" style="margin-top:14px;">Guardar Límites</button>
      </form>`);

    $('m-form-pres').addEventListener('submit', (e) => {
      e.preventDefault();
      const map = {};
      document.querySelectorAll('.mp-lim').forEach((el) => {
        map[el.dataset.key] = round2(parseFloat(el.value) || 0);
      });
      state.db.presupuestos = map;
      encolarOperacion({ action: 'presupuestos', method: 'POST', body: { presupuestos: map } });
      cerrarModal();
      renderDesdeLocal();
      sincronizarTodo(false);
    });
  });

  // Controles Resumen
  $('sel-periodo').addEventListener('change', () => {
    state.periodo = $('sel-periodo').value;
    renderDesdeLocal();
  });
  $('sel-gas-filtro').addEventListener('change', renderListaGastos);

  function descargarCsv(tipo) {
    if (!navigator.onLine) {
      alert('Conéctate a internet para descargar el CSV desde tu servidor cPanel.');
      return;
    }
    window.location.href = `${API_URL}?action=export_csv&tipo=${encodeURIComponent(tipo)}&token=${encodeURIComponent(state.token)}`;
  }
  $('btn-export-gastos').addEventListener('click', () => descargarCsv('gastos'));
  $('btn-export-ingresos').addEventListener('click', () => descargarCsv('ingresos'));
  $('btn-export-cuentas').addEventListener('click', () => descargarCsv('cuentas'));

  $('btn-cargar-ejemplo').addEventListener('click', async () => {
    if (!navigator.onLine) {
      alert('Conéctate a internet para cargar datos de ejemplo en tu MySQL.');
      return;
    }
    if (!confirm('¿Cargar registros de ejemplo en Soles en tu base de datos MySQL?')) return;
    try {
      await apiFetch('cargar_ejemplo', { method: 'POST' });
      await sincronizarTodo(true);
    } catch (err) {
      alert(err.message);
    }
  });

  $('btn-cerrar-sesion').addEventListener('click', () => {
    if (state.queue.length > 0 && !confirm(`Tienes ${state.queue.length} movimiento(s) pendiente(s) por subir. Quedarán guardados en este equipo para tu cuenta cuando vuelvas a entrar. ¿Cerrar sesión?`)) {
      return;
    }
    logoutToAuth('');
  });

  // ---------------- AUTO-SYNC AL VOLVER INTERNET ----------------
  window.addEventListener('online', () => {
    actualizarIndicadorSync();
    sincronizarTodo(true);
  });

  window.addEventListener('offline', () => {
    actualizarIndicadorSync();
  });

  document.addEventListener('visibilitychange', () => {
    if (!document.hidden && navigator.onLine && state.token) {
      sincronizarTodo(false);
    }
  });

  setInterval(() => {
    if (navigator.onLine && state.queue.length > 0 && state.token && !state.syncing) {
      sincronizarTodo(false);
    }
  }, 20000);

  // ---------------- PWA INSTALL & SERVICE WORKER (AUTO-UPDATE) ----------------
  let swReg = null;
  let reloadingForUpdate = false;

  function mostrarAvisoActualizacionPwa(waitingWorker) {
    const btn = $('pwa-update-pill');
    if (!btn || !waitingWorker) return;
    btn.classList.remove('hidden');
    btn.onclick = () => {
      btn.textContent = 'Actualizando...';
      waitingWorker.postMessage({ type: 'SKIP_WAITING' });
    };
  }

  if ('serviceWorker' in navigator) {
    navigator.serviceWorker.addEventListener('controllerchange', () => {
      if (reloadingForUpdate) return;
      reloadingForUpdate = true;
      window.location.reload();
    });

    navigator.serviceWorker.register('./sw.js').then((reg) => {
      swReg = reg;
      if (reg.waiting && navigator.serviceWorker.controller) {
        mostrarAvisoActualizacionPwa(reg.waiting);
      }
      reg.addEventListener('updatefound', () => {
        const nw = reg.installing;
        if (!nw) return;
        nw.addEventListener('statechange', () => {
          if (nw.state === 'installed' && navigator.serviceWorker.controller) {
            mostrarAvisoActualizacionPwa(nw);
          }
        });
      });
    }).catch(() => {});

    window.addEventListener('online', () => { if (swReg) swReg.update().catch(() => {}); });
    document.addEventListener('visibilitychange', () => {
      if (!document.hidden && navigator.onLine && swReg) swReg.update().catch(() => {});
    });
  }

  window.addEventListener('beforeinstallprompt', (e) => {
    e.preventDefault();
    state.deferredPrompt = e;
    $('btn-install-pwa').classList.remove('hidden');
  });

  $('btn-install-pwa').addEventListener('click', async () => {
    if (!state.deferredPrompt) return;
    state.deferredPrompt.prompt();
    await state.deferredPrompt.userChoice;
    state.deferredPrompt = null;
    $('btn-install-pwa').classList.add('hidden');
  });

  // ---------------- INICIO ----------------
  async function boot() {
    setAuthMode('login');
    $('ing-fecha').value = hoyIso();
    $('gas-fecha').value = hoyIso();
    $('cue-inicio').value = hoyIso();
    $('cue-venc').value = hoyIso(30);

    // Si ya tiene token + usuario guardados:
    // - Sin internet: abre directo con los datos locales de ese usuario
    // - Con internet: entra inmediato y sincroniza en segundo plano
    if (state.token && state.user && state.user.id) {
      $('screen-auth').classList.add('hidden');
      $('app-shell').classList.remove('hidden');
      actualizarBadgeUsuario();
      renderDesdeLocal();
      mostrarMenuInicio();
      actualizarIndicadorSync();

      if (navigator.onLine) {
        sincronizarTodo(false);
      }
      return;
    }

    logoutToAuth('');
    if (navigator.onLine) {
      try {
        const info = await apiFetch('auth_info');
        if (info && info.has_users === false) {
          setAuthMode('register');
          $('auth-sub').textContent = 'Crea tu primera cuenta de administrador';
        }
      } catch {
        // Ignorar si no hay red
      }
    }
  }

  boot();
})();
