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
