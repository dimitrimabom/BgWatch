//! Les appels Windows pour surveiller les processus : liste, heure de départ, ligne de commande,
//! dossier de travail, CPU, mémoire et disque. Seule partie « dangereuse » du cerveau : tout le reste
//! est de la logique pure testée (`brain::scan`). Portage de `Native.cs` (processus).

use std::collections::HashMap;
use std::ffi::c_void;

use windows_sys::Win32::Foundation::{CloseHandle, HANDLE, INVALID_HANDLE_VALUE};
use windows_sys::Win32::System::Diagnostics::Debug::ReadProcessMemory;
use windows_sys::Win32::System::Diagnostics::ToolHelp::{CreateToolhelp32Snapshot, PROCESSENTRY32W, Process32FirstW, Process32NextW, TH32CS_SNAPPROCESS};
use windows_sys::Win32::System::ProcessStatus::{K32GetProcessMemoryInfo, PROCESS_MEMORY_COUNTERS};
use windows_sys::Win32::System::Threading::{
    GetExitCodeProcess, GetProcessIoCounters, GetProcessTimes, IO_COUNTERS, IsWow64Process, OpenProcess, PROCESS_QUERY_LIMITED_INFORMATION,
    PROCESS_SYNCHRONIZE, PROCESS_VM_READ,
};

use crate::brain::scan::{ProcEntry, ProcInfo, ProcLookup};

#[link(name = "ntdll", kind = "raw-dylib")]
unsafe extern "system" {
    fn NtQueryInformationProcess(h: HANDLE, class: u32, buf: *mut c_void, len: u32, ret: *mut u32) -> i32;
}

const STILL_ACTIVE: u32 = 259;
const STATUS_INFO_LENGTH_MISMATCH: i32 = 0xC000_0004u32 as i32;

/// Un processus ouvert, refermé tout seul.
pub struct Handle(HANDLE);

impl Drop for Handle {
    fn drop(&mut self) {
        unsafe { CloseHandle(self.0) };
    }
}

impl Handle {
    /// Avec lecture de la mémoire (pour la ligne de commande) si possible, sinon en lecture simple.
    pub fn open(pid: u32) -> Option<Handle> {
        unsafe {
            let mut h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_VM_READ | PROCESS_SYNCHRONIZE, 0, pid);
            if h.is_null() {
                h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SYNCHRONIZE, 0, pid);
            }
            (!h.is_null()).then_some(Handle(h))
        }
    }

    /// Heure de démarrage (FILETIME).
    pub fn creation(&self) -> Option<i64> {
        unsafe {
            let (mut c, mut e, mut k, mut u) = (std::mem::zeroed(), std::mem::zeroed(), std::mem::zeroed(), std::mem::zeroed());
            (GetProcessTimes(self.0, &mut c, &mut e, &mut k, &mut u) != 0).then(|| ft(c))
        }
    }

    /// Ligne de commande (ProcessCommandLineInformation, Windows 8.1 et après).
    pub fn command_line(&self) -> Option<String> {
        let mut size = 2048usize;
        for _ in 0..3 {
            let mut buf = vec![0u64; size.div_ceil(8)]; // aligné sur 8 octets
            let mut ret = 0u32;
            let status = unsafe { NtQueryInformationProcess(self.0, 60, buf.as_mut_ptr().cast(), size as u32, &mut ret) };
            if status == 0 {
                // UNICODE_STRING { u16 Length; u16 MaximumLength; PWSTR Buffer } : Buffer pointe dans notre tampon.
                let len = unsafe { *buf.as_ptr().cast::<u16>() } as usize;
                let ptr = unsafe { *buf.as_ptr().cast::<*const u16>().add(1) };
                if ptr.is_null() || len == 0 {
                    return Some(String::new());
                }
                let chars = unsafe { std::slice::from_raw_parts(ptr, len / 2) };
                return Some(String::from_utf16_lossy(chars));
            }
            if status == STATUS_INFO_LENGTH_MISMATCH && ret as usize > size {
                size = ret as usize;
                continue;
            }
            return None;
        }
        None
    }

    /// Dossier de travail d'un processus 64 bits (PEB → paramètres → CurrentDirectory) ; None si illisible.
    pub fn current_directory(&self) -> Option<String> {
        unsafe {
            let mut wow = 0;
            if IsWow64Process(self.0, &mut wow) != 0 && wow != 0 {
                return None;
            }
            let mut pbi = [0u64; 6]; // PROCESS_BASIC_INFORMATION, 48 octets
            if NtQueryInformationProcess(self.0, 0, pbi.as_mut_ptr().cast(), 48, std::ptr::null_mut()) != 0 {
                return None;
            }
            let peb = pbi[1] as usize;
            let pars = self.read_u64(peb + 0x20)? as usize;
            let mut us = [0u8; 16];
            self.read(pars + 0x38, &mut us)?;
            let len = u16::from_le_bytes([us[0], us[1]]) as usize;
            let buf = u64::from_le_bytes(us[8..16].try_into().ok()?) as usize;
            if len == 0 || len > 4096 || buf == 0 {
                return None;
            }
            let mut raw = vec![0u8; len];
            self.read(buf, &mut raw)?;
            let w: Vec<u16> = raw.chunks_exact(2).map(|c| u16::from_le_bytes([c[0], c[1]])).collect();
            Some(String::from_utf16_lossy(&w).trim_end_matches('\\').to_string())
        }
    }

    unsafe fn read(&self, addr: usize, out: &mut [u8]) -> Option<()> {
        let mut n = 0usize;
        let ok = unsafe { ReadProcessMemory(self.0, addr as *const c_void, out.as_mut_ptr().cast(), out.len(), &mut n) };
        (ok != 0).then_some(())
    }

    unsafe fn read_u64(&self, addr: usize) -> Option<u64> {
        let mut b = [0u8; 8];
        unsafe { self.read(addr, &mut b)? };
        Some(u64::from_le_bytes(b))
    }

    /// Compteurs du moment.
    pub fn sample(&self) -> Sample {
        unsafe {
            let (mut c, mut e, mut k, mut u) = (std::mem::zeroed(), std::mem::zeroed(), std::mem::zeroed(), std::mem::zeroed());
            let cpu = if GetProcessTimes(self.0, &mut c, &mut e, &mut k, &mut u) != 0 { ft(k) as u64 + ft(u) as u64 } else { 0 };
            let mut io: IO_COUNTERS = std::mem::zeroed();
            let io = if GetProcessIoCounters(self.0, &mut io) != 0 { io.ReadTransferCount + io.WriteTransferCount + io.OtherTransferCount } else { 0 };
            let mut m: PROCESS_MEMORY_COUNTERS = std::mem::zeroed();
            let mem = if K32GetProcessMemoryInfo(self.0, &mut m, std::mem::size_of::<PROCESS_MEMORY_COUNTERS>() as u32) != 0 { m.WorkingSetSize as u64 } else { 0 };
            Sample { cpu_100ns: cpu, io_bytes: io, memory: mem }
        }
    }

    /// Code de sortie ; None tant que le processus tourne.
    pub fn exit_code(&self) -> Option<u32> {
        let mut code = 0u32;
        unsafe { (GetExitCodeProcess(self.0, &mut code) != 0 && code != STILL_ACTIVE).then_some(code) }
    }
}

fn ft(f: windows_sys::Win32::Foundation::FILETIME) -> i64 {
    ((f.dwHighDateTime as i64) << 32) | f.dwLowDateTime as i64
}

#[derive(Debug, Clone, Copy, Default)]
pub struct Sample {
    /// Temps processeur cumulé (noyau + utilisateur), en 100 ns.
    pub cpu_100ns: u64,
    pub io_bytes: u64,
    pub memory: u64,
}

/// Tous les processus du moment.
pub fn snapshot() -> Vec<ProcEntry> {
    let mut list = Vec::with_capacity(512);
    unsafe {
        let snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if snap == INVALID_HANDLE_VALUE || snap.is_null() {
            return list;
        }
        let mut e: PROCESSENTRY32W = std::mem::zeroed();
        e.dwSize = std::mem::size_of::<PROCESSENTRY32W>() as u32;
        if Process32FirstW(snap, &mut e) != 0 {
            loop {
                let n = e.szExeFile.iter().position(|&c| c == 0).unwrap_or(e.szExeFile.len());
                list.push(ProcEntry { pid: e.th32ProcessID, ppid: e.th32ParentProcessID, name: String::from_utf16_lossy(&e.szExeFile[..n]) });
                if Process32NextW(snap, &mut e) == 0 {
                    break;
                }
            }
        }
        CloseHandle(snap);
    }
    list
}

/// Garde les processus ouverts d'un passage à l'autre (même numéro + même nom = même processus).
#[derive(Default)]
pub struct WinLookup {
    cache: HashMap<u32, (String, Option<Handle>, Option<ProcInfo>)>,
}

impl WinLookup {
    pub fn new() -> Self {
        Self::default()
    }

    /// Le processus ouvert, s'il existe.
    pub fn handle(&self, pid: u32) -> Option<&Handle> {
        self.cache.get(&pid).and_then(|(_, h, _)| h.as_ref())
    }

    /// Referme ce qui n'existe plus.
    pub fn retain(&mut self, alive: &[ProcEntry]) {
        self.cache.retain(|pid, (name, _, _)| alive.iter().any(|e| e.pid == *pid && e.name == *name));
    }
}

impl ProcLookup for WinLookup {
    fn info(&mut self, e: &ProcEntry) -> Option<ProcInfo> {
        let fresh = !matches!(self.cache.get(&e.pid), Some((n, _, _)) if *n == e.name);
        if fresh {
            let h = Handle::open(e.pid);
            let info = h.as_ref().and_then(|h| h.creation().map(|creation| ProcInfo { creation, cmdline: h.command_line().unwrap_or_default() }));
            self.cache.insert(e.pid, (e.name.clone(), h, info));
        }
        self.cache.get(&e.pid).and_then(|(_, _, i)| i.clone())
    }
}

// ── Écran d'une console ──────────────────────────────────────────────────────────────────────────

use std::sync::atomic::{AtomicBool, Ordering};

use windows_sys::Win32::Storage::FileSystem::{CreateFileW, FILE_SHARE_READ, FILE_SHARE_WRITE, OPEN_EXISTING};
use windows_sys::Win32::System::Console::{
    AttachConsole, CONSOLE_SCREEN_BUFFER_INFO, COORD, FreeConsole, GetConsoleScreenBufferInfo, ReadConsoleOutputCharacterW, SetConsoleCtrlHandler,
};

use crate::brain::progress::ConsoleTail;

static HANDLER_SET: AtomicBool = AtomicBool::new(false);

/// Gardé : sans lui, un Ctrl+C tapé dans la console observée arrêterait BgWatch.
unsafe extern "system" fn ignore_ctrl(_: u32) -> i32 {
    1
}

/// Lit le texte visible de la console d'un autre processus (quelques lignes autour du curseur et le
/// haut de la fenêtre). Une seule console à la fois par processus : à appeler depuis un seul fil.
pub fn read_console(pid: u32, lines_above: i32, top_lines: i32) -> Option<ConsoleTail> {
    const GENERIC_READ: u32 = 0x8000_0000;
    const GENERIC_WRITE: u32 = 0x4000_0000;
    unsafe {
        FreeConsole();
        if AttachConsole(pid) == 0 {
            return None;
        }
        let result = (|| {
            if !HANDLER_SET.swap(true, Ordering::AcqRel) {
                SetConsoleCtrlHandler(Some(ignore_ctrl), 1);
            }
            let name: Vec<u16> = "CONOUT$\0".encode_utf16().collect();
            let h = CreateFileW(name.as_ptr(), GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, std::ptr::null(), OPEN_EXISTING, 0, std::ptr::null_mut());
            if h == INVALID_HANDLE_VALUE || h.is_null() {
                return None;
            }
            let out = (|| {
                let mut info: CONSOLE_SCREEN_BUFFER_INFO = std::mem::zeroed();
                if GetConsoleScreenBufferInfo(h, &mut info) == 0 {
                    return None;
                }
                let width = (info.dwSize.X as i32).max(1);
                let cursor_y = info.dwCursorPosition.Y as i32;
                let win_top = info.srWindow.Top as i32;
                let bottom = (cursor_y.max(info.srWindow.Bottom as i32)).min(cursor_y + 2).min(info.dwSize.Y as i32 - 1);
                let top = 0.max(win_top).max(cursor_y - lines_above).min(cursor_y);
                let mut buf = vec![0u16; width as usize];
                let mut read_line = |y: i32| -> String {
                    let mut n = 0u32;
                    ReadConsoleOutputCharacterW(h, buf.as_mut_ptr(), width as u32, COORD { X: 0, Y: y as i16 }, &mut n);
                    String::from_utf16_lossy(&buf[..(n as usize).min(width as usize)]).trim_end().to_string()
                };
                let lines: Vec<String> = (top..=bottom).map(&mut read_line).collect();
                let top_end = (win_top + top_lines).min(info.dwSize.Y as i32);
                let tops: Vec<String> = (win_top..top_end).filter(|y| *y < top || *y > bottom).map(&mut read_line).collect();
                Some(ConsoleTail { lines, cursor_index: (cursor_y - top).max(0) as usize, top_lines: tops })
            })();
            CloseHandle(h);
            out
        })();
        FreeConsole();
        result
    }
}

/// Temps depuis la dernière action au clavier ou à la souris, en secondes.
pub fn idle_seconds() -> u64 {
    use windows_sys::Win32::System::SystemInformation::GetTickCount;
    use windows_sys::Win32::UI::Input::KeyboardAndMouse::{GetLastInputInfo, LASTINPUTINFO};
    let mut li = LASTINPUTINFO { cbSize: std::mem::size_of::<LASTINPUTINFO>() as u32, dwTime: 0 };
    unsafe {
        if GetLastInputInfo(&mut li) == 0 {
            return 0;
        }
        (GetTickCount().wrapping_sub(li.dwTime) / 1000) as u64
    }
}

/// Une seule BgWatch à la fois : faux si une autre instance tient déjà le verrou (le verrou est gardé jusqu'à la fin).
pub fn single_instance() -> bool {
    use windows_sys::Win32::Foundation::{GetLastError, ERROR_ALREADY_EXISTS};
    use windows_sys::Win32::System::Threading::CreateMutexW;
    let name: Vec<u16> = "Local\\BgWatch-Rust-SingleInstance".encode_utf16().chain(std::iter::once(0)).collect();
    unsafe {
        let h = CreateMutexW(std::ptr::null(), 0, name.as_ptr());
        !h.is_null() && GetLastError() != ERROR_ALREADY_EXISTS
    }
}
