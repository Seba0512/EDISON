// Cliente web de ventas (§10.2). Sin framework y sin recursos externos (R5).
//   CWP1: login/logout stateless con JWT; el token vive en sessionStorage (no en localStorage, §17).
//   CWP2: catálogo por REST.   CWP3: cambios de precio y disponibilidad empujados por WebSocket.
//   CWP4: reservas confirmadas con botón Pagar y estado de los pagos.
// Todo lo que viene del servidor se pone con textContent, nunca con innerHTML (evita XSS).
'use strict';

const CLAVE_SESION = 'edison.sesion';
const ESPERA_RECONEXION_MS = 2000;
const REFRESCO_PAGOS_MS = 3000;
const DURACION_RESALTADO_MS = 1000;

const formatoDinero = new Intl.NumberFormat('es-UY', { maximumFractionDigits: 2 });
const formatoFecha = new Intl.DateTimeFormat('es-UY', { dateStyle: 'short', timeStyle: 'short' });

const $ = (id) => document.getElementById(id);

// ---------------------------------------------------------------------------------------------
// Llamadas a la API: mismo origen que la página, así no hace falta CORS.
// ---------------------------------------------------------------------------------------------

class ErrorDeApi extends Error {
    constructor(estado, mensaje) {
        super(mensaje);
        this.estado = estado;
    }
}

async function api(ruta, { metodo = 'GET', cuerpo } = {}) {
    const sesion = leerSesion();
    const cabeceras = { Accept: 'application/json' };
    if (cuerpo !== undefined) cabeceras['Content-Type'] = 'application/json';
    if (sesion) cabeceras.Authorization = `Bearer ${sesion.token}`;

    let respuesta;
    try {
        respuesta = await fetch(ruta, {
            method: metodo,
            headers: cabeceras,
            body: cuerpo === undefined ? undefined : JSON.stringify(cuerpo)
        });
    } catch {
        throw new ErrorDeApi(0, 'No se pudo conectar con el servidor web.');
    }

    const datos = await leerJson(respuesta);
    if (respuesta.ok) return datos;

    // Un 401 con sesión es un token vencido o inválido: se cierra la sesión local.
    if (respuesta.status === 401 && sesion && ruta !== '/api/sesiones') {
        cerrarSesionLocal('Tu sesión venció. Volvé a ingresar.');
    }
    throw new ErrorDeApi(respuesta.status, mensajeDeError(respuesta, datos));
}

async function leerJson(respuesta) {
    const tipo = respuesta.headers.get('Content-Type') ?? '';
    if (respuesta.status === 204 || !tipo.includes('json')) return null;
    try {
        return await respuesta.json();
    } catch {
        return null;
    }
}

// Los errores llegan como ProblemDetails: el detail es el mensaje para el usuario.
function mensajeDeError(respuesta, problema) {
    if (problema?.detail) return problema.detail;
    if (problema?.title) return problema.title;
    if (problema?.errors) return Object.values(problema.errors).flat().join(' ');
    return `Error ${respuesta.status}`;
}

// ---------------------------------------------------------------------------------------------
// Sesión (CWP1)
// ---------------------------------------------------------------------------------------------

let vencimientoDeSesion = null;

function leerSesion() {
    try {
        const sesion = JSON.parse(sessionStorage.getItem(CLAVE_SESION));
        if (!sesion?.token || Date.parse(sesion.expiraEn) <= Date.now()) return null;
        return sesion;
    } catch {
        return null;
    }
}

// El nombre se lee del claim sub del token: es el mismo que usa el servidor, ya normalizado.
function usuarioDelToken(token) {
    try {
        const base64 = token.split('.')[1].replace(/-/g, '+').replace(/_/g, '/');
        const bytes = Uint8Array.from(atob(base64), (c) => c.charCodeAt(0));
        return JSON.parse(new TextDecoder().decode(bytes)).sub ?? '';
    } catch {
        return '';
    }
}

async function iniciarSesion(evento) {
    evento.preventDefault();
    const usuario = $('login-usuario').value.trim();
    const clave = $('login-clave').value;
    const boton = evento.submitter;
    boton.disabled = true;
    try {
        const sesion = await api('/api/sesiones', { metodo: 'POST', cuerpo: { usuario, clave } });
        sessionStorage.setItem(CLAVE_SESION, JSON.stringify({
            token: sesion.token,
            expiraEn: sesion.expiraEn,
            usuario: usuarioDelToken(sesion.token) || usuario
        }));
        $('form-login').reset();
        ocultarAviso();
        mostrarSesion();
    } catch (error) {
        mostrarAviso(error.message, 'error');
    } finally {
        boton.disabled = false;
    }
}

// Stateless: el servidor no guarda nada; salir es descartar el token. Se avisa igual al servidor
// (204) y, si falla, el token se borra de todos modos.
async function salir() {
    try {
        await api('/api/sesiones/actual', { metodo: 'DELETE' });
    } catch {
        // Sin conexión o token ya vencido: igual se sale.
    }
    cerrarSesionLocal('Saliste de la sesión.');
}

function cerrarSesionLocal(mensaje) {
    sessionStorage.removeItem(CLAVE_SESION);
    clearTimeout(vencimientoDeSesion);
    detenerRefrescoDePagos();
    $('dialogo-pago').close();
    mostrarSesion();
    if (mensaje) mostrarAviso(mensaje, 'info');
}

function mostrarSesion() {
    const sesion = leerSesion();
    const conSesion = sesion !== null;
    $('form-login').hidden = conSesion;
    $('sesion').hidden = !conSesion;
    $('seccion-reservas').hidden = !conSesion;
    $('seccion-pagos').hidden = !conSesion;
    clearTimeout(vencimientoDeSesion);
    if (!conSesion) {
        $('tabla-reservas').replaceChildren();
        $('tabla-pagos').replaceChildren();
        return;
    }

    $('sesion-usuario').textContent = sesion.usuario;
    vencimientoDeSesion = setTimeout(() => cerrarSesionLocal('Tu sesión venció. Volvé a ingresar.'),
        Math.max(0, Date.parse(sesion.expiraEn) - Date.now()));
    cargarReservas();
    cargarPagos();
}

// ---------------------------------------------------------------------------------------------
// Catálogo (CWP2) y catálogo en vivo (CWP3)
// ---------------------------------------------------------------------------------------------

const filasDelCatalogo = new Map();   // nombre del modelo → fila de la tabla
let cargandoCatalogo = false;
let cambiosEnEspera = [];

// Primero se abre el WebSocket y recién después se pide la foto completa por REST: así no se
// pierde ningún cambio. Los que llegan mientras se carga la foto se aplican después.
function conectarCatalogo() {
    const esquema = location.protocol === 'https:' ? 'wss' : 'ws';
    const socket = new WebSocket(`${esquema}://${location.host}/ws/catalogo`);
    socket.onopen = () => {
        marcarConexion(true);
        cargarCatalogo();
    };
    socket.onmessage = (evento) => recibirCambio(evento.data);
    socket.onclose = () => {
        marcarConexion(false);
        setTimeout(conectarCatalogo, ESPERA_RECONEXION_MS);
    };
}

function marcarConexion(conectado) {
    const indicador = $('estado-vivo');
    indicador.textContent = conectado ? 'En vivo' : 'Reconectando…';
    indicador.classList.toggle('desconectado', !conectado);
}

async function cargarCatalogo() {
    cargandoCatalogo = true;
    try {
        const modelos = await api('/api/modelos');
        filasDelCatalogo.clear();
        $('tabla-catalogo').replaceChildren();
        for (const modelo of modelos) actualizarModelo(modelo, false);
        mostrarVacio('catalogo-vacio', filasDelCatalogo.size === 0);
    } catch (error) {
        mostrarAviso(`No se pudo cargar el catálogo: ${error.message}`, 'error');
    } finally {
        cargandoCatalogo = false;
        const pendientes = cambiosEnEspera;
        cambiosEnEspera = [];
        pendientes.forEach(aplicarCambio);
    }
}

function recibirCambio(texto) {
    let cambio;
    try {
        cambio = JSON.parse(texto);
    } catch {
        return;
    }
    if (cargandoCatalogo) cambiosEnEspera.push(cambio);
    else aplicarCambio(cambio);
}

// Un manejador por tipo de mensaje (§8.1), igual que del lado del servidor.
const manejadoresDeCambios = {
    'modelo.actualizado': (modelo) => {
        actualizarModelo(modelo, true);
        // Si la disponibilidad bajó puede ser una reserva propia recién confirmada (o una venta).
        if (leerSesion()) programarRecargaDeReservas();
    },
    'modelo.eliminado': (modelo) => eliminarModelo(modelo.nombre)
};

function aplicarCambio(cambio) {
    const manejar = manejadoresDeCambios[cambio?.tipo];
    if (manejar && cambio.modelo?.nombre) manejar(cambio.modelo);
}

function actualizarModelo(modelo, resaltar) {
    let fila = filasDelCatalogo.get(modelo.nombre);
    if (!fila) {
        fila = crearFila(['nombre', 'descripcion opcional', 'precio numero', 'disponibles numero']);
        fila.celdas.nombre.textContent = modelo.nombre;
        filasDelCatalogo.set(modelo.nombre, fila);
        insertarOrdenado(fila);
        mostrarVacio('catalogo-vacio', false);
        if (resaltar) resaltarElemento(fila.tr);
    }

    // El WebSocket no trae la descripción: se conserva la que vino por REST.
    if (modelo.descripcion !== undefined) fila.celdas.descripcion.textContent = modelo.descripcion;
    cambiarCelda(fila.celdas.precio, `$ ${formatoDinero.format(modelo.precio)}`, resaltar);
    const disponibles = modelo.disponibles > 0 ? `${modelo.disponibles} de ${modelo.stockTotal}` : 'Agotado';
    cambiarCelda(fila.celdas.disponibles, disponibles, resaltar);
    fila.celdas.disponibles.classList.toggle('agotado', modelo.disponibles <= 0);
}

function eliminarModelo(nombre) {
    const fila = filasDelCatalogo.get(nombre);
    if (!fila) return;
    filasDelCatalogo.delete(nombre);
    fila.tr.classList.add('saliendo');
    setTimeout(() => {
        fila.tr.remove();
        mostrarVacio('catalogo-vacio', filasDelCatalogo.size === 0);
    }, DURACION_RESALTADO_MS);
}

function insertarOrdenado(fila) {
    const cuerpo = $('tabla-catalogo');
    const nombre = fila.celdas.nombre.textContent;
    const siguiente = [...cuerpo.rows].find((tr) => tr.cells[0].textContent.localeCompare(nombre, 'es') > 0);
    cuerpo.insertBefore(fila.tr, siguiente ?? null);
}

// Solo se resalta si el valor cambió de verdad: la celda que cambia se ilumina un segundo.
function cambiarCelda(celda, texto, resaltar) {
    if (celda.textContent === texto) return;
    celda.textContent = texto;
    if (resaltar) resaltarElemento(celda);
}

function resaltarElemento(elemento) {
    elemento.classList.remove('resaltada');
    void elemento.offsetWidth;   // reinicia la animación si llegan dos cambios seguidos
    elemento.classList.add('resaltada');
}

// ---------------------------------------------------------------------------------------------
// Mis reservas confirmadas (CWP4)
// ---------------------------------------------------------------------------------------------

let recargaDeReservas = null;

function programarRecargaDeReservas() {
    clearTimeout(recargaDeReservas);
    recargaDeReservas = setTimeout(cargarReservas, 300);
}

async function cargarReservas() {
    if (!leerSesion()) return;
    try {
        const reservas = await api('/api/reservas?estado=Confirmada');
        if (!leerSesion()) return;
        const cuerpo = $('tabla-reservas');
        cuerpo.replaceChildren(...reservas.map(filaDeReserva));
        mostrarVacio('reservas-vacio', reservas.length === 0);
    } catch (error) {
        if (error.estado !== 401) mostrarAviso(`No se pudieron cargar tus reservas: ${error.message}`, 'error');
    }
}

function filaDeReserva(reserva) {
    const fila = crearFila(['modelo', 'id codigo', 'precio numero', 'accion']);
    fila.celdas.modelo.textContent = reserva.modelo;
    fila.celdas.id.textContent = reserva.idReserva.slice(0, 8);
    fila.celdas.id.title = reserva.idReserva;
    fila.celdas.precio.textContent = `$ ${formatoDinero.format(reserva.precioReservado)}`;

    const boton = document.createElement('button');
    boton.type = 'button';
    if (reserva.idPagoEnCurso) {
        boton.textContent = 'Pago en curso';
        boton.disabled = true;
        boton.className = 'secundario';
    } else {
        boton.textContent = 'Pagar';
        boton.addEventListener('click', () => abrirPago(reserva));
    }
    fila.celdas.accion.append(boton);
    return fila.tr;
}

// ---------------------------------------------------------------------------------------------
// Pagar (CWP4): POST /api/pagos → 202. El servidor de pagos decide y responde lo que corresponda.
// ---------------------------------------------------------------------------------------------

let reservaAPagar = null;

function abrirPago(reserva) {
    reservaAPagar = reserva;
    $('form-pago').reset();
    $('pago-error').hidden = true;
    $('pago-resumen').textContent =
        `${reserva.modelo} · $ ${formatoDinero.format(reserva.precioReservado)} (precio congelado al reservar)`;
    $('dialogo-pago').showModal();
    $('pago-tarjeta').focus();
}

async function confirmarPago(evento) {
    evento.preventDefault();
    if (!reservaAPagar) return;
    const tarjeta = $('pago-tarjeta').value.replace(/\s+/g, '');
    const urlWebhook = $('pago-webhook').value.trim();
    const boton = $('boton-confirmar-pago');
    boton.disabled = true;
    try {
        const pago = await api('/api/pagos', {
            metodo: 'POST',
            cuerpo: { idReserva: reservaAPagar.idReserva, tarjeta, urlWebhook: urlWebhook || null }
        });
        $('dialogo-pago').close();
        mostrarAviso(`Pago registrado (${pago?.estado ?? 'Pendiente'}). Lo vas a ver en "Mis pagos".`, 'exito');
        cargarReservas();
        cargarPagos();
    } catch (error) {
        if (error.estado === 401) return;
        $('pago-error').textContent = error.message;
        $('pago-error').hidden = false;
    } finally {
        boton.disabled = false;
    }
}

// ---------------------------------------------------------------------------------------------
// Mis pagos (CWP4): polling acotado cada 3 s solo mientras haya alguno Pendiente (§10.2).
// ---------------------------------------------------------------------------------------------

let refrescoDePagos = null;
const estadosConocidos = new Map();   // id del pago → último estado mostrado

async function cargarPagos() {
    detenerRefrescoDePagos();
    if (!leerSesion()) return;
    try {
        const pagos = await api('/api/pagos');
        if (!leerSesion()) return;
        pagos.sort((a, b) => Date.parse(b.creado) - Date.parse(a.creado));

        let algunoTermino = false;
        const filas = pagos.map((pago) => {
            const anterior = estadosConocidos.get(pago.id);
            const cambio = anterior !== undefined && anterior !== pago.estado;
            if (cambio && anterior === 'Pendiente') algunoTermino = true;
            estadosConocidos.set(pago.id, pago.estado);
            return filaDePago(pago, cambio);
        });
        $('tabla-pagos').replaceChildren(...filas);
        mostrarVacio('pagos-vacio', pagos.length === 0);

        // Acreditado → la reserva pasa a Vendida; Rechazado → se puede volver a pagar.
        if (algunoTermino) cargarReservas();
        if (pagos.some((pago) => pago.estado === 'Pendiente')) {
            refrescoDePagos = setTimeout(cargarPagos, REFRESCO_PAGOS_MS);
        }
    } catch (error) {
        if (error.estado !== 401) {
            mostrarAviso(`No se pudieron cargar tus pagos: ${error.message}`, 'error');
            refrescoDePagos = setTimeout(cargarPagos, REFRESCO_PAGOS_MS);
        }
    }
}

function detenerRefrescoDePagos() {
    clearTimeout(refrescoDePagos);
    refrescoDePagos = null;
}

function filaDePago(pago, cambio) {
    const fila = crearFila(['modelo', 'importe numero', 'tarjeta codigo', 'estado', 'creado', 'procesado']);
    fila.celdas.modelo.textContent = pago.modelo;
    fila.celdas.importe.textContent = `$ ${formatoDinero.format(pago.importe)}`;
    fila.celdas.tarjeta.textContent = `•••• ${pago.tarjetaUltimos4}`;

    const etiqueta = document.createElement('span');
    etiqueta.className = `etiqueta ${String(pago.estado).toLowerCase()}`;
    etiqueta.textContent = pago.estado;
    fila.celdas.estado.append(etiqueta);
    if (pago.motivoRechazo) {
        const motivo = document.createElement('small');
        motivo.className = 'motivo';
        motivo.textContent = pago.motivoRechazo;
        fila.celdas.estado.append(motivo);
    }

    fila.celdas.creado.textContent = fecha(pago.creado);
    fila.celdas.procesado.textContent = fecha(pago.procesado);
    if (cambio) resaltarElemento(fila.celdas.estado);
    return fila.tr;
}

// ---------------------------------------------------------------------------------------------
// Utilidades de la vista
// ---------------------------------------------------------------------------------------------

// Crea una fila con una celda por nombre; "precio numero" = celda "precio" con la clase "numero".
function crearFila(columnas) {
    const tr = document.createElement('tr');
    const celdas = {};
    for (const columna of columnas) {
        const [nombre, ...clases] = columna.split(' ');
        const td = document.createElement('td');
        td.className = clases.join(' ');
        tr.append(td);
        celdas[nombre] = td;
    }
    return { tr, celdas };
}

function fecha(valor) {
    return valor ? formatoFecha.format(new Date(valor)) : '—';
}

function mostrarVacio(id, vacio) {
    $(id).hidden = !vacio;
}

let ocultarAvisoLuego = null;

function mostrarAviso(texto, tipo) {
    const aviso = $('aviso');
    aviso.textContent = texto;
    aviso.dataset.tipo = tipo;
    aviso.hidden = false;
    clearTimeout(ocultarAvisoLuego);
    ocultarAvisoLuego = setTimeout(ocultarAviso, 6000);
}

function ocultarAviso() {
    $('aviso').hidden = true;
}

// ---------------------------------------------------------------------------------------------
// Arranque
// ---------------------------------------------------------------------------------------------

document.addEventListener('DOMContentLoaded', () => {
    $('form-login').addEventListener('submit', iniciarSesion);
    $('boton-salir').addEventListener('click', salir);
    $('form-pago').addEventListener('submit', confirmarPago);
    $('boton-cancelar-pago').addEventListener('click', () => $('dialogo-pago').close());
    $('boton-recargar-reservas').addEventListener('click', cargarReservas);
    $('boton-recargar-pagos').addEventListener('click', cargarPagos);
    $('dialogo-pago').addEventListener('close', () => { reservaAPagar = null; });
    mostrarSesion();
    conectarCatalogo();
});
