//! Lien avec l'appli Android : chiffrement des échanges, serveur local, balise de découverte, lien du QR code.
//! Rien ne passe par Internet. Portage de `PhoneLink.cs` (même protocole que l'appli).
//!
//! Une trame = longueur (4 octets, gros-boutiste), nonce aléatoire (12 octets), texte chiffré AES-256-GCM,
//! étiquette (16 octets). Le sens (« pc>phone » ou « phone>pc ») est authentifié avec la trame.

use std::io::{Read, Write};
use std::net::{IpAddr, Ipv4Addr, SocketAddr, TcpListener, TcpStream, UdpSocket};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Mutex};
use std::time::Duration;

use aes_gcm::aead::{generic_array::GenericArray, Aead, KeyInit, OsRng, Payload};
use aes_gcm::aead::rand_core::RngCore;
use aes_gcm::Aes256Gcm;
use base64::engine::general_purpose::{STANDARD, URL_SAFE_NO_PAD};
use base64::Engine;
use serde_json::{json, Value};

pub const TO_PHONE: &str = "pc>phone";
pub const TO_PC: &str = "phone>pc";
pub const MAX_FRAME: usize = 16 * 1024;
pub const DEFAULT_PORT: u16 = 47821;
pub const BEACON_PORT: u16 = 47822;
pub const WEB_PAIR: &str = "https://bgwatch.vercel.app/pair";

pub fn new_key() -> [u8; 32] {
    let mut k = [0u8; 32];
    OsRng.fill_bytes(&mut k);
    k
}

pub fn new_id() -> String {
    let mut b = [0u8; 6];
    OsRng.fill_bytes(&mut b);
    b.iter().map(|x| format!("{x:02x}")).collect()
}

pub fn key_from_base64(s: &str) -> Option<[u8; 32]> {
    STANDARD.decode(s.trim()).ok()?.try_into().ok()
}

pub fn key_to_base64(k: &[u8; 32]) -> String {
    STANDARD.encode(k)
}

/// Trame complète, longueur comprise, prête à écrire sur la connexion.
pub fn seal(key: &[u8; 32], direction: &str, json: &str) -> Vec<u8> {
    let cipher = Aes256Gcm::new(GenericArray::from_slice(key));
    let mut nonce = [0u8; 12];
    OsRng.fill_bytes(&mut nonce);
    let ct = cipher.encrypt(GenericArray::from_slice(&nonce), Payload { msg: json.as_bytes(), aad: direction.as_bytes() }).expect("chiffrement");
    let mut frame = Vec::with_capacity(4 + 12 + ct.len());
    frame.extend_from_slice(&((12 + ct.len()) as u32).to_be_bytes());
    frame.extend_from_slice(&nonce);
    frame.extend_from_slice(&ct);
    frame
}

/// Déchiffre le corps d'une trame (sans sa longueur) ; None si la clé, le sens ou le contenu ne vont pas.
pub fn open(key: &[u8; 32], direction: &str, body: &[u8]) -> Option<String> {
    if body.len() < 12 + 16 {
        return None;
    }
    let cipher = Aes256Gcm::new(GenericArray::from_slice(key));
    let plain = cipher.decrypt(GenericArray::from_slice(&body[..12]), Payload { msg: &body[12..], aad: direction.as_bytes() }).ok()?;
    String::from_utf8(plain).ok()
}

/// « https://bgwatch.vercel.app/pair#v=1&id=…&n=…&p=…&h=ip1,ip2&k=… » (clé en base64url). Les données sont après
/// le « # » : le navigateur ne les envoie jamais à un serveur.
pub fn pair_link(pc_id: &str, pc_name: &str, port: u16, hosts: &[String], key: &[u8; 32]) -> String {
    let name: String = pc_name.bytes().map(|b| if b.is_ascii_alphanumeric() || b"-_.~".contains(&b) { (b as char).to_string() } else { format!("%{b:02X}") }).collect();
    format!("{WEB_PAIR}#v=1&id={pc_id}&n={name}&p={port}&h={}&k={}", hosts.join(","), URL_SAFE_NO_PAD.encode(key))
}

/// Adresses IPv4 de ce PC sur un réseau local : celle de la route par défaut d'abord, puis les autres.
pub fn local_addresses() -> Vec<Ipv4Addr> {
    let mut list: Vec<Ipv4Addr> = Vec::new();
    // Aucune donnée n'est envoyée : « connect » sur UDP choisit seulement la carte réseau qui sortirait.
    if let Ok(s) = UdpSocket::bind("0.0.0.0:0") {
        if s.connect("8.8.8.8:80").is_ok() {
            if let Ok(SocketAddr::V4(a)) = s.local_addr() {
                list.push(*a.ip());
            }
        }
    }
    if let Ok(name) = std::env::var("COMPUTERNAME") {
        if let Ok(addrs) = std::net::ToSocketAddrs::to_socket_addrs(&(name.as_str(), 0)) {
            for a in addrs {
                if let IpAddr::V4(ip) = a.ip() {
                    if !ip.is_loopback() && !ip.is_link_local() && !ip.is_unspecified() && !list.contains(&ip) {
                        list.push(ip);
                    }
                }
            }
        }
    }
    list.retain(|ip| !ip.is_loopback() && !ip.is_unspecified());
    list
}

struct Client {
    id: u64,
    name: String,
    stream: Arc<Mutex<TcpStream>>,
}

struct Inner {
    key: [u8; 32],
    port: u16,
    pc_id: String,
    pc_name: String,
    clients: Mutex<Vec<Client>>,
    last_state: Mutex<Option<String>>,
    stop: AtomicBool,
    next_id: AtomicU64,
}

pub struct PhoneLink {
    inner: Arc<Inner>,
    pub error: Option<String>,
}

fn read_frame(s: &mut TcpStream, key: &[u8; 32]) -> Option<String> {
    let mut len = [0u8; 4];
    s.read_exact(&mut len).ok()?;
    let n = u32::from_be_bytes(len) as usize;
    if !(28..=MAX_FRAME).contains(&n) {
        return None;
    }
    let mut body = vec![0u8; n];
    s.read_exact(&mut body).ok()?;
    open(key, TO_PC, &body)
}

fn write_json(inner: &Inner, stream: &Mutex<TcpStream>, json: &str) -> bool {
    let frame = seal(&inner.key, TO_PHONE, json);
    match stream.lock() {
        Ok(mut s) => s.write_all(&frame).is_ok(),
        Err(_) => false,
    }
}

fn serve(inner: Arc<Inner>, tcp: TcpStream) {
    let _ = tcp.set_nodelay(true);
    let _ = tcp.set_nonblocking(false);
    let _ = tcp.set_write_timeout(Some(Duration::from_secs(10)));
    let Ok(mut reader) = tcp.try_clone() else { return };
    // Premier message : « hello » chiffré avec la clé, dans les 10 s. Sinon, on raccroche sans rien dire.
    let _ = reader.set_read_timeout(Some(Duration::from_secs(10)));
    let Some(hello) = read_frame(&mut reader, &inner.key) else { return };
    let Ok(v) = serde_json::from_str::<Value>(&hello) else { return };
    if v["t"].as_str() != Some("hello") {
        return;
    }
    let _ = reader.set_read_timeout(None);
    let name: String = v["name"].as_str().unwrap_or("Android").chars().take(40).collect();
    let stream = Arc::new(Mutex::new(tcp));
    let welcome = json!({"t": "welcome", "pc": inner.pc_name, "v": env!("CARGO_PKG_VERSION")}).to_string();
    if !write_json(&inner, &stream, &welcome) {
        return;
    }
    let id = inner.next_id.fetch_add(1, Ordering::Relaxed);
    if let Ok(mut c) = inner.clients.lock() {
        c.push(Client { id, name, stream: stream.clone() });
    }
    // Le téléphone qui vient de se connecter reçoit tout de suite l'état courant.
    let st = inner.last_state.lock().ok().and_then(|g| g.clone());
    if let Some(st) = st {
        write_json(&inner, &stream, &st);
    }
    // Ensuite il répond aux « ping » : on lit jusqu'à la déconnexion.
    while !inner.stop.load(Ordering::Relaxed) && read_frame(&mut reader, &inner.key).is_some() {}
    if let Ok(mut c) = inner.clients.lock() {
        c.retain(|x| x.id != id);
    }
}

fn broadcast(inner: &Inner, json: &str) {
    let all: Vec<(u64, Arc<Mutex<TcpStream>>)> = inner.clients.lock().map(|c| c.iter().map(|x| (x.id, x.stream.clone())).collect()).unwrap_or_default();
    for (id, s) in all {
        if !write_json(inner, &s, json) {
            if let Ok(g) = s.lock() {
                let _ = g.shutdown(std::net::Shutdown::Both); // la boucle de lecture le retirera
            }
            if let Ok(mut c) = inner.clients.lock() {
                c.retain(|x| x.id != id);
            }
        }
    }
}

impl PhoneLink {
    pub fn start(key: [u8; 32], port: u16, pc_id: &str, pc_name: &str) -> Self {
        let inner = Arc::new(Inner {
            key,
            port,
            pc_id: pc_id.to_string(),
            pc_name: pc_name.to_string(),
            clients: Mutex::new(Vec::new()),
            last_state: Mutex::new(None),
            stop: AtomicBool::new(false),
            next_id: AtomicU64::new(1),
        });
        let listener = match TcpListener::bind(("0.0.0.0", port)).and_then(|l| l.set_nonblocking(true).map(|_| l)) {
            Ok(l) => l,
            Err(_) => return Self { inner, error: Some(format!("Port {port} déjà utilisé")) },
        };
        let i = inner.clone();
        std::thread::spawn(move || {
            while !i.stop.load(Ordering::Relaxed) {
                match listener.accept() {
                    Ok((tcp, _)) => {
                        let i2 = i.clone();
                        std::thread::spawn(move || serve(i2, tcp));
                    }
                    Err(_) => std::thread::sleep(Duration::from_millis(150)),
                }
            }
        });
        let i = inner.clone();
        std::thread::spawn(move || {
            let msg = format!("BGW1 {} {}", i.pc_id, i.port);
            let Ok(udp) = UdpSocket::bind("0.0.0.0:0") else { return };
            let _ = udp.set_broadcast(true);
            let mut tick = 0u32;
            while !i.stop.load(Ordering::Relaxed) {
                if tick % 50 == 0 {
                    let mut targets = vec![Ipv4Addr::BROADCAST];
                    for ip in local_addresses() {
                        let o = ip.octets();
                        targets.push(Ipv4Addr::new(o[0], o[1], o[2], 255)); // réseau domestique en /24
                    }
                    for t in targets {
                        let _ = udp.send_to(msg.as_bytes(), (t, BEACON_PORT));
                    }
                }
                tick += 1;
                std::thread::sleep(Duration::from_millis(100));
            }
        });
        let i = inner.clone();
        std::thread::spawn(move || {
            let mut waited = 0u32;
            while !i.stop.load(Ordering::Relaxed) {
                std::thread::sleep(Duration::from_millis(500));
                waited += 1;
                if waited >= 60 {
                    waited = 0;
                    broadcast(&i, "{\"t\":\"ping\"}");
                }
            }
        });
        Self { inner, error: None }
    }

    pub fn port(&self) -> u16 {
        self.inner.port
    }

    pub fn connected(&self) -> Vec<String> {
        self.inner.clients.lock().map(|c| c.iter().map(|x| x.name.clone()).collect()).unwrap_or_default()
    }

    /// Envoie une notification à tous les téléphones connectés ; renvoie leur nombre.
    pub fn send(&self, title: &str, text: &str, failed: bool) -> usize {
        let n = self.connected().len();
        if n > 0 {
            let json = json!({"t": "notify", "title": super::brain::phone_state::clip(title, 120), "text": super::brain::phone_state::clip(text, 300), "failed": failed}).to_string();
            let inner = self.inner.clone();
            std::thread::spawn(move || broadcast(&inner, &json));
        }
        n
    }

    /// État en direct : envoyé aux téléphones connectés et gardé pour ceux qui se connecteront ensuite.
    pub fn set_state(&self, json: &str) {
        if let Ok(mut s) = self.inner.last_state.lock() {
            *s = Some(json.to_string());
        }
        if !self.connected().is_empty() {
            let (inner, json) = (self.inner.clone(), json.to_string());
            std::thread::spawn(move || broadcast(&inner, &json));
        }
    }
}

impl Drop for PhoneLink {
    fn drop(&mut self) {
        self.inner.stop.store(true, Ordering::Relaxed);
        if let Ok(c) = self.inner.clients.lock() {
            for x in c.iter() {
                if let Ok(s) = x.stream.lock() {
                    let _ = s.shutdown(std::net::Shutdown::Both);
                }
            }
        }
        // Réveille la boucle d'acceptation.
        let _ = TcpStream::connect_timeout(&SocketAddr::from(([127, 0, 0, 1], self.inner.port)), Duration::from_millis(200));
    }
}

/// Le QR code du lien d'association, en pixels RGBA (module de `scale` pixels, marge de 4 modules).
pub fn qr_rgba(data: &str, scale: usize) -> Option<(Vec<u8>, usize)> {
    use qrcode::{Color, QrCode};
    let code = QrCode::new(data.as_bytes()).ok()?;
    let w = code.width();
    let side = (w + 8) * scale;
    let mut px = vec![255u8; side * side * 4];
    for y in 0..w {
        for x in 0..w {
            if code[(x, y)] == Color::Dark {
                for dy in 0..scale {
                    for dx in 0..scale {
                        let i = (((y + 4) * scale + dy) * side + (x + 4) * scale + dx) * 4;
                        px[i..i + 3].copy_from_slice(&[0, 0, 0]);
                    }
                }
            }
        }
    }
    Some((px, side))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_sealed_frame_opens_only_in_its_direction_with_its_key() {
        let key = new_key();
        let frame = seal(&key, TO_PHONE, r#"{"t":"ping"}"#);
        assert_eq!(u32::from_be_bytes(frame[..4].try_into().unwrap()) as usize, frame.len() - 4);
        assert_eq!(open(&key, TO_PHONE, &frame[4..]).as_deref(), Some(r#"{"t":"ping"}"#));
        assert!(open(&key, TO_PC, &frame[4..]).is_none());
        assert!(open(&new_key(), TO_PHONE, &frame[4..]).is_none());
        let mut bad = frame.clone();
        let last = bad.len() - 1;
        bad[last] ^= 1;
        assert!(open(&key, TO_PHONE, &bad[4..]).is_none());
    }

    #[test]
    fn the_pairing_link_carries_everything_after_the_hash() {
        let key = [7u8; 32];
        let l = pair_link("abc123", "MON PC", 47821, &["192.168.1.5".into(), "10.0.0.2".into()], &key);
        assert!(l.starts_with("https://bgwatch.vercel.app/pair#v=1&id=abc123&n=MON%20PC&p=47821&h=192.168.1.5,10.0.0.2&k="));
        assert!(!l.contains('=') || !l.ends_with('='));
        assert_eq!(key_from_base64(&key_to_base64(&key)), Some(key));
        assert!(key_from_base64("trop court").is_none());
    }

    #[test]
    fn a_phone_that_knows_the_key_gets_welcome_state_and_notifications() {
        let key = new_key();
        let port = 47900 + (std::process::id() % 90) as u16;
        let link = PhoneLink::start(key, port, "test01", "PC-TEST");
        assert!(link.error.is_none());
        link.set_state(r#"{"t":"state","now":1}"#);

        // Un intrus sans la bonne clé est raccroché sans réponse.
        let mut bad = TcpStream::connect(("127.0.0.1", port)).unwrap();
        bad.write_all(&seal(&new_key(), TO_PC, r#"{"t":"hello"}"#)).unwrap();
        bad.set_read_timeout(Some(Duration::from_secs(2))).unwrap();
        let mut buf = [0u8; 4];
        assert!(bad.read(&mut buf).map(|n| n == 0).unwrap_or(true));

        let mut s = TcpStream::connect(("127.0.0.1", port)).unwrap();
        s.set_read_timeout(Some(Duration::from_secs(3))).unwrap();
        s.write_all(&seal(&key, TO_PC, r#"{"t":"hello","name":"Pixel"}"#)).unwrap();
        let welcome = read_frame_with(&mut s, &key).unwrap();
        assert!(welcome.contains("\"welcome\"") && welcome.contains("PC-TEST"));
        assert!(read_frame_with(&mut s, &key).unwrap().contains("\"state\""));
        assert_eq!(link.connected(), vec!["Pixel".to_string()]);
        assert_eq!(link.send("Terminé : build", "réussi", false), 1);
        assert!(read_frame_with(&mut s, &key).unwrap().contains("\"notify\""));
        drop(s);
        drop(link);
    }

    fn read_frame_with(s: &mut TcpStream, key: &[u8; 32]) -> Option<String> {
        let mut len = [0u8; 4];
        s.read_exact(&mut len).ok()?;
        let mut body = vec![0u8; u32::from_be_bytes(len) as usize];
        s.read_exact(&mut body).ok()?;
        open(key, TO_PHONE, &body)
    }

    #[test]
    fn the_qr_code_is_drawn_with_a_quiet_zone() {
        let (px, side) = qr_rgba("https://bgwatch.vercel.app/pair#v=1", 4).unwrap();
        assert_eq!(px.len(), side * side * 4);
        assert_eq!(&px[..4], &[255, 255, 255, 255]); // la marge est blanche
        assert!(px.chunks(4).any(|p| p[0] == 0));
    }
}
