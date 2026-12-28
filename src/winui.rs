//! Petits gestes Windows du panneau : presse-papiers, confirmation, dossier, terminal.

use std::os::windows::process::CommandExt;
use std::process::Command;

use windows_sys::Win32::Foundation::{GlobalFree, HANDLE};
use windows_sys::Win32::System::DataExchange::{CloseClipboard, EmptyClipboard, OpenClipboard, SetClipboardData};
use windows_sys::Win32::System::Memory::{GlobalAlloc, GlobalLock, GlobalUnlock, GMEM_MOVEABLE};
use windows_sys::Win32::UI::WindowsAndMessaging::{MessageBoxW, IDYES, MB_ICONQUESTION, MB_TOPMOST, MB_YESNO};

const CF_UNICODETEXT: u32 = 13;
const NO_WINDOW: u32 = 0x0800_0000;

fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(std::iter::once(0)).collect()
}

/// Met du texte dans le presse-papiers (Unicode).
pub fn copy(text: &str) -> bool {
    let w = wide(text);
    unsafe {
        if OpenClipboard(std::ptr::null_mut()) == 0 {
            return false;
        }
        EmptyClipboard();
        let mem = GlobalAlloc(GMEM_MOVEABLE, w.len() * 2);
        if mem.is_null() {
            CloseClipboard();
            return false;
        }
        let p = GlobalLock(mem) as *mut u16;
        if p.is_null() {
            GlobalFree(mem);
            CloseClipboard();
            return false;
        }
        std::ptr::copy_nonoverlapping(w.as_ptr(), p, w.len());
        GlobalUnlock(mem);
        let ok = !SetClipboardData(CF_UNICODETEXT, mem as HANDLE).is_null();
        if !ok {
            GlobalFree(mem);
        }
        CloseClipboard();
        ok
    }
}

/// Question oui / non, au premier plan.
pub fn confirm(title: &str, text: &str) -> bool {
    let (t, c) = (wide(title), wide(text));
    unsafe { MessageBoxW(std::ptr::null_mut(), c.as_ptr(), t.as_ptr(), MB_YESNO | MB_ICONQUESTION | MB_TOPMOST) == IDYES }
}

pub fn open_folder(path: &str) {
    let _ = Command::new("explorer.exe").arg(path).spawn();
}

/// Windows Terminal dans le dossier, sinon PowerShell.
pub fn open_terminal(path: &str) {
    if Command::new("wt.exe").args(["-d", path]).creation_flags(NO_WINDOW).spawn().is_err() {
        let _ = Command::new("powershell.exe").args(["-NoExit", "-Command", &format!("Set-Location -LiteralPath '{}'", path.replace('\'', "''"))]).spawn();
    }
}

/// Lance un plan de relance dans une nouvelle fenêtre de console.
pub fn start_plan(p: &crate::brain::rerun::Plan) {
    const NEW_CONSOLE: u32 = 0x0000_0010;
    let mut c = Command::new(&p.exe);
    // Arguments bruts : les guillemets sont déjà posés selon les règles de Windows.
    for a in &p.args {
        c.raw_arg(a);
    }
    let _ = c.current_dir(&p.folder).creation_flags(NEW_CONSOLE).spawn();
}

/// Message d'information avec un seul bouton.
pub fn info(title: &str, text: &str) {
    use windows_sys::Win32::UI::WindowsAndMessaging::{MB_ICONINFORMATION, MB_OK};
    let (t, c) = (wide(title), wide(text));
    unsafe { MessageBoxW(std::ptr::null_mut(), c.as_ptr(), t.as_ptr(), MB_OK | MB_ICONINFORMATION | MB_TOPMOST) };
}

/// Ctrl+Alt+B est enfoncé en ce moment (lu à chaque tour du minuteur, sans crochet système).
pub fn hotkey_down() -> bool {
    use windows_sys::Win32::UI::Input::KeyboardAndMouse::{GetAsyncKeyState, VK_CONTROL, VK_MENU};
    unsafe { GetAsyncKeyState(VK_CONTROL as i32) < 0 && GetAsyncKeyState(VK_MENU as i32) < 0 && GetAsyncKeyState(0x42) < 0 }
}

/// Ouvre une adresse web dans le navigateur par défaut (https seulement).
pub fn open_url(url: &str) {
    if url.starts_with("https://") {
        let _ = Command::new("rundll32.exe").args(["url.dll,FileProtocolHandler", url]).spawn();
    }
}
