use std::path::PathBuf;
use std::process::{Child, Command};
use std::sync::Mutex;
use tauri::{Manager, RunEvent};

/// El proceso .NET con el engine. La app lo arranca al abrirse y lo cierra al salir.
struct Server(Mutex<Option<Child>>);

const SERVER_NAME: &str = "xpress-engine-server";

/// Dónde está el servidor, en este orden:
/// 1. la variable XPRESS_ENGINE_SERVER (para pruebas);
/// 2. junto al ejecutable de la app (la app instalada: el instalador lo deja ahí);
/// 3. la ruta de desarrollo (el binario compilado por `dotnet build`).
/// Siempre con la extensión del sistema (`.exe` en Windows).
fn server_path() -> PathBuf {
    if let Ok(path) = std::env::var("XPRESS_ENGINE_SERVER") {
        return PathBuf::from(path);
    }
    let file = format!("{SERVER_NAME}{}", std::env::consts::EXE_SUFFIX);
    if let Some(next_to_app) = std::env::current_exe().ok().and_then(|exe| exe.parent().map(|dir| dir.join(&file))) {
        if next_to_app.exists() {
            return next_to_app;
        }
    }
    PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("../../server/bin/Debug/net11.0").join(file)
}

fn start_server() -> Option<Child> {
    let path = server_path();
    let mut command = Command::new(&path);
    // --parent: si la app muere de golpe (sin pasar por Exit), el servidor se cierra solo.
    command.args(["--port", "5199", "--parent", &std::process::id().to_string()]);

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

#[cfg_attr(mobile, tauri::mobile_entry_point)]
pub fn run() {
    let app = tauri::Builder::default()
        .manage(Server(Mutex::new(None)))
        .setup(|app| {
            if cfg!(debug_assertions) {
                app.handle().plugin(
                    tauri_plugin_log::Builder::default()
                        .level(log::LevelFilter::Info)
                        .build(),
                )?;
            }
            *app.state::<Server>().0.lock().unwrap() = start_server();
            Ok(())
        })
        .build(tauri::generate_context!())
        .expect("error al construir la app");

    app.run(|handle, event| {
        if let RunEvent::Exit = event {
            if let Some(mut child) = handle.state::<Server>().0.lock().unwrap().take() {
                let _ = child.kill();
                let _ = child.wait();
            }
        }
    });
}
