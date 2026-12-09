use std::path::{Path, PathBuf};
use std::process::{Child, Command};
use std::sync::Mutex;
use std::sync::atomic::{AtomicU64, Ordering};
use std::time::Duration;
use serde::{Deserialize, Serialize};
use tauri::{Manager, PhysicalPosition, PhysicalSize, RunEvent, WebviewWindow, WindowEvent};

/// Los dos procesos .NET de la demo: el engine y el publicador de Telegram. La app los arranca al
/// abrirse y los cierra al salir.
struct Processes {
    server: Mutex<Option<Child>>,
    telegram: Mutex<Option<Child>>,
}

const SERVER_NAME: &str = "xpress-engine-server";
const TELEGRAM_NAME: &str = "xpress-copy-telegram";

/// Dónde está un proceso auxiliar, en este orden:
/// 1. su variable de entorno (para pruebas);
/// 2. junto al ejecutable de la app (la app instalada: el instalador lo deja ahí);
/// 3. la ruta de desarrollo (el binario compilado por `dotnet build`).
/// Siempre con la extensión del sistema (`.exe` en Windows).
fn sidecar_path(env: &str, name: &str, dev_dir: &str) -> PathBuf {
    if let Ok(path) = std::env::var(env) {
        return PathBuf::from(path);
    }
    let file = format!("{name}{}", std::env::consts::EXE_SUFFIX);
    if let Some(next_to_app) = std::env::current_exe().ok().and_then(|exe| exe.parent().map(|dir| dir.join(&file))) {
        if next_to_app.exists() {
            return next_to_app;
        }
    }
    PathBuf::from(env!("CARGO_MANIFEST_DIR")).join(dev_dir).join(file)
}

fn server_path() -> PathBuf {
    sidecar_path("XPRESS_ENGINE_SERVER", SERVER_NAME, "../../../../src/Xpress.Engine.Server/bin/Debug/net11.0")
}

fn telegram_path() -> PathBuf {
    sidecar_path("XPRESS_TELEGRAM", TELEGRAM_NAME, "../../../../samples/Xpress.Engine.Desktop.Telegram/bin/Debug/net11.0")
}

fn start_server() -> Option<Child> {
    let path = server_path();
    let mut command = Command::new(&path);
    // --parent: si la app muere de golpe (sin pasar por Exit), el servidor se cierra solo.
    // --pipe: la shell puede mandar tareas de copia (docs/pipe.md).
    command.args(["--port", "5199", "--parent", &std::process::id().to_string(), "--pipe"]);

    // En Windows el servidor es un programa de consola: que no abra una ventana negra.
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        const CREATE_NO_WINDOW: u32 = 0x0800_0000;
        command.creation_flags(CREATE_NO_WINDOW);
    }

    match command.spawn() {
        Ok(child) => Some(child),
        Err(error) => {
            eprintln!("No se pudo arrancar el servidor del engine ({}): {error}", path.display());
            None
        }
    }
}

/// El publicador de Telegram de la demo (solo lee /api/snapshot y escribe en el canal).
fn start_telegram(data_dir: Option<&Path>) -> Option<Child> {
    let path = telegram_path();
    let parent = std::process::id().to_string();
    let mut command = Command::new(&path);
    command.args(["--port", "5201", "--engine", "http://127.0.0.1:5199/", "--parent", parent.as_str()]);
    if let Some(dir) = data_dir {
        command.arg("--data-dir").arg(dir);
    }

    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        const CREATE_NO_WINDOW: u32 = 0x0800_0000;
        command.creation_flags(CREATE_NO_WINDOW);
    }

    match command.spawn() {
        Ok(child) => Some(child),
        Err(error) => {
            eprintln!("No se pudo arrancar el publicador de Telegram ({}): {error}", path.display());
            None
        }
    }
}

// ───────── ventana: posición y tamaño, como el Copier ─────────

/// Posición y tamaño de la ventana (en píxeles de pantalla) y si estaba maximizada.
#[derive(Serialize, Deserialize, Clone, Copy, Debug)]
struct WindowState {
    x: i32,
    y: i32,
    width: u32,
    height: u32,
    maximized: bool,
}

/// El último estado visto (sin maximizar) y un contador para guardar con retardo.
struct WindowMemory {
    state: Mutex<Option<WindowState>>,
    changes: AtomicU64,
}

/// Cuánto tiene que quedar visible en algún monitor para usar la posición guardada, como el Copier.
const VISIBLE_MARGIN: i32 = 40;

fn window_file(window: &WebviewWindow) -> Option<PathBuf> {
    window.app_handle().path().app_data_dir().ok().map(|dir| dir.join("window.json"))
}

fn load_window_state(window: &WebviewWindow) -> Option<WindowState> {
    let text = std::fs::read_to_string(window_file(window)?).ok()?;
    serde_json::from_str(&text).ok()
}

/// Escritura atómica: un fichero temporal y renombrar. Un apagón nunca lo deja a medias.
fn save_window_state(window: &WebviewWindow, state: &WindowState) {
    let Some(path) = window_file(window) else { return };
    if let Some(dir) = path.parent() {
        let _ = std::fs::create_dir_all(dir);
    }
    let Ok(text) = serde_json::to_string(state) else { return };
    let temp = path.with_extension("json.tmp");
    if std::fs::write(&temp, text).is_ok() {
        let _ = std::fs::rename(&temp, &path);
    }
}

/// ¿Queda al menos un trozo de la ventana visible en algún monitor? (Si se desconectó el monitor donde estaba, no.)
fn is_on_screen(window: &WebviewWindow, state: &WindowState) -> bool {
    let Ok(monitors) = window.available_monitors() else { return false };
    monitors.iter().any(|m| {
        let (mx, my) = (m.position().x, m.position().y);
        let (mw, mh) = (m.size().width as i32, m.size().height as i32);
        let left = state.x.max(mx);
        let right = (state.x + state.width as i32).min(mx + mw);
        let top = state.y.max(my);
        let bottom = (state.y + state.height as i32).min(my + mh);
        right - left >= VISIBLE_MARGIN && bottom - top >= VISIBLE_MARGIN
    })
}

/// Al abrir: la posición y el tamaño de la última vez si caben en pantalla; si no, centrada con el tamaño por defecto.
fn restore_window(window: &WebviewWindow) {
    if let Some(state) = load_window_state(window) {
        if is_on_screen(window, &state) {
            let _ = window.set_size(PhysicalSize::new(state.width, state.height));
            let _ = window.set_position(PhysicalPosition::new(state.x, state.y));
            if state.maximized {
                let _ = window.maximize();
            }
        } else {
            let _ = window.center();
        }
        *window.state::<WindowMemory>().state.lock().unwrap() = Some(state);
    }
    let _ = window.show();
}

/// Lo que se ve ahora. Maximizada o minimizada se conserva la posición normal de antes.
fn current_state(window: &WebviewWindow, previous: Option<WindowState>) -> Option<WindowState> {
    if window.is_minimized().unwrap_or(false) {
        return previous;
    }
    let maximized = window.is_maximized().unwrap_or(false);
    if maximized {
        return previous.map(|p| WindowState { maximized: true, ..p });
    }
    let position = window.outer_position().ok()?;
    let size = window.inner_size().ok()?;
    Some(WindowState { x: position.x, y: position.y, width: size.width, height: size.height, maximized: false })
}

/// Al mover o redimensionar: se guarda medio segundo después del último cambio.
fn remember_window(window: &WebviewWindow) {
    let memory = window.state::<WindowMemory>();
    let previous = *memory.state.lock().unwrap();
    let Some(state) = current_state(window, previous) else { return };
    *memory.state.lock().unwrap() = Some(state);
    let change = memory.changes.fetch_add(1, Ordering::SeqCst) + 1;
    let window = window.clone();
    std::thread::spawn(move || {
        std::thread::sleep(Duration::from_millis(500));
        let memory = window.state::<WindowMemory>();
        if memory.changes.load(Ordering::SeqCst) == change {
            if let Some(state) = *memory.state.lock().unwrap() {
                save_window_state(&window, &state);
            }
        }
    });
}

// ───────── teclas pulsadas al soltar ─────────

/// Las teclas modificadoras (y el botón derecho) pulsadas ahora mismo, en todo el sistema. Al arrastrar desde el Finder o el
/// Explorador la ventana no tiene el foco y la página no recibe las teclas: hay que preguntar al sistema.
#[derive(Serialize, Clone, Copy, Default)]
struct Modifiers {
    ctrl: bool,
    alt: bool,
    shift: bool,
    meta: bool,
    /// Botón derecho del ratón: arrastrar con él (en el Explorador) fuerza «Ficheros», como en el Copier.
    right: bool,
}

#[cfg(target_os = "macos")]
fn read_modifiers() -> Modifiers {
    #[link(name = "CoreGraphics", kind = "framework")]
    unsafe extern "C" {
        fn CGEventSourceFlagsState(state_id: i32) -> u64;
        fn CGEventSourceButtonState(state_id: i32, button: u32) -> bool;
    }
    const COMBINED_SESSION_STATE: i32 = 0;
    const RIGHT_BUTTON: u32 = 1;
    // SAFETY: funciones de CoreGraphics sin punteros: solo leen el estado del teclado y del ratón.
    let flags = unsafe { CGEventSourceFlagsState(COMBINED_SESSION_STATE) };
    let right = unsafe { CGEventSourceButtonState(COMBINED_SESSION_STATE, RIGHT_BUTTON) };
    Modifiers {
        shift: flags & 0x0002_0000 != 0,
        ctrl: flags & 0x0004_0000 != 0,
        alt: flags & 0x0008_0000 != 0,
        meta: flags & 0x0010_0000 != 0,
        right,
    }
}

#[cfg(windows)]
fn read_modifiers() -> Modifiers {
    #[link(name = "user32")]
    unsafe extern "system" {
        fn GetAsyncKeyState(key: i32) -> i16;
    }
    // SAFETY: función de user32 sin punteros: solo lee el estado de una tecla.
    let down = |key: i32| unsafe { GetAsyncKeyState(key) } as u16 & 0x8000 != 0;
    Modifiers {
        shift: down(0x10),
        ctrl: down(0x11),
        alt: down(0x12),
        meta: down(0x5B) || down(0x5C),
        // VK_RBUTTON: el botón derecho lógico (respeta los botones cambiados para zurdos).
        right: down(0x02),
    }
}

#[cfg(not(any(target_os = "macos", windows)))]
fn read_modifiers() -> Modifiers {
    Modifiers::default()
}

#[tauri::command]
fn modifiers() -> Modifiers {
    read_modifiers()
}

#[cfg_attr(mobile, tauri::mobile_entry_point)]
pub fn run() {
    let app = tauri::Builder::default()
        .manage(Processes { server: Mutex::new(None), telegram: Mutex::new(None) })
        .manage(WindowMemory { state: Mutex::new(None), changes: AtomicU64::new(0) })
        .invoke_handler(tauri::generate_handler![modifiers])
        .on_window_event(|window, event| {
            let Some(window) = window.app_handle().get_webview_window(window.label()) else { return };
            match event {
                WindowEvent::Moved(_) | WindowEvent::Resized(_) => remember_window(&window),
                WindowEvent::CloseRequested { .. } => {
                    let previous = *window.state::<WindowMemory>().state.lock().unwrap();
                    if let Some(state) = current_state(&window, previous) {
                        save_window_state(&window, &state);
                    }
                }
                _ => {}
            }
        })
        .setup(|app| {
            if cfg!(debug_assertions) {
                app.handle().plugin(
                    tauri_plugin_log::Builder::default()
                        .level(log::LevelFilter::Info)
                        .build(),
                )?;
            }
            let data_dir = app.path().app_data_dir().map(|dir| dir.join("telegram")).ok();
            if let Some(dir) = data_dir.as_deref() {
                let _ = std::fs::create_dir_all(dir);
            }
            *app.state::<Processes>().server.lock().unwrap() = start_server();
            *app.state::<Processes>().telegram.lock().unwrap() = start_telegram(data_dir.as_deref());
            if let Some(window) = app.get_webview_window("main") {
                restore_window(&window);
            }
            Ok(())
        })
        .build(tauri::generate_context!())
        .expect("error al construir la app");

    app.run(|handle, event| {
        if let RunEvent::Exit = event {
            let processes = handle.state::<Processes>();
            for slot in [&processes.server, &processes.telegram] {
                if let Some(mut process) = slot.lock().unwrap().take() {
                    let _ = process.kill();
                    let _ = process.wait();
                }
            }
        }
    });
}
