use std::process::{Child, Command};
use std::sync::Mutex;
use tauri::{Manager, RunEvent};

/// El proceso .NET con el engine. La app lo arranca al abrirse y lo cierra al salir.
struct Server(Mutex<Option<Child>>);

fn start_server() -> Option<Child> {
    // En desarrollo, el binario compilado del servidor; XPRESS_ENGINE_SERVER permite apuntar a otro.
    let path = std::env::var("XPRESS_ENGINE_SERVER").unwrap_or_else(|_| {
        concat!(env!("CARGO_MANIFEST_DIR"), "/../../server/bin/Debug/net11.0/xpress-engine-server").to_string()
    });
    match Command::new(&path)
        // --parent: si la app muere de golpe (sin pasar por Exit), el servidor se cierra solo.
        .args(["--port", "5199", "--parent", &std::process::id().to_string()])
        .spawn() {
        Ok(child) => Some(child),
        Err(error) => {
            eprintln!("No se pudo arrancar el servidor del engine ({path}): {error}");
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
