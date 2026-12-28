//! Icône de la barre des tâches : anneau de progression, rotation si le pourcentage est inconnu,
//! nombre de tâches en cours au centre. Fond transparent, dessinée point par point (32 x 32).

const SIZE: usize = 32;
const SUB: usize = 4;

/// Ce que l'icône doit montrer.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Look {
    /// Nombre de tâches en cours.
    pub count: usize,
    /// Avancement moyen de 0 à 100, si toutes les tâches le donnent.
    pub percent: Option<f64>,
    /// Position de la rotation (une unité = 40 degrés).
    pub phase: u32,
    /// Barre des tâches claire : traits foncés.
    pub light: bool,
}

type Rgb = (f32, f32, f32);

fn rgb(h: u32) -> Rgb {
    (((h >> 16) & 255) as f32, ((h >> 8) & 255) as f32, (h & 255) as f32)
}

/// Distance d'un point à un segment.
fn seg(px: f32, py: f32, a: (f32, f32), b: (f32, f32)) -> f32 {
    let (dx, dy) = (b.0 - a.0, b.1 - a.1);
    let l = dx * dx + dy * dy;
    let t = if l == 0.0 { 0.0 } else { (((px - a.0) * dx + (py - a.1) * dy) / l).clamp(0.0, 1.0) };
    ((px - (a.0 + t * dx)).powi(2) + (py - (a.1 + t * dy)).powi(2)).sqrt()
}

/// Traits des chiffres 2 à 9 et du « + », dans une boîte de 0 à 1 (largeur) sur 0 à 1 (hauteur).
fn glyph(c: char) -> &'static [((f32, f32), (f32, f32))] {
    const TL: (f32, f32) = (0.0, 0.0);
    const TR: (f32, f32) = (1.0, 0.0);
    const ML: (f32, f32) = (0.0, 0.5);
    const MR: (f32, f32) = (1.0, 0.5);
    const BL: (f32, f32) = (0.0, 1.0);
    const BR: (f32, f32) = (1.0, 1.0);
    match c {
        '2' => &[(TL, TR), (TR, MR), (MR, ML), (ML, BL), (BL, BR)],
        '3' => &[(TL, TR), (TR, BR), (ML, MR), (BL, BR)],
        '4' => &[(TL, ML), (ML, MR), (TR, BR)],
        '5' => &[(TR, TL), (TL, ML), (ML, MR), (MR, BR), (BR, BL)],
        '6' => &[(TR, TL), (TL, BL), (BL, BR), (BR, MR), (MR, ML)],
        '7' => &[(TL, TR), (TR, BR)],
        '8' => &[(TL, TR), (TR, BR), (BR, BL), (BL, TL), (ML, MR)],
        '9' => &[(MR, ML), (ML, TL), (TL, TR), (TR, BR), (BR, BL)],
        '+' => &[((0.5, 0.2), (0.5, 0.8)), ((0.1, 0.5), (0.9, 0.5))],
        _ => &[],
    }
}

/// Dessine l'icône : 32 x 32 pixels RGBA, fond transparent.
pub fn render(look: Look) -> Vec<u8> {
    let (fg, accent, track) = if look.light { (rgb(0x1f1f1f), rgb(0x2f5fd0), rgb(0xb4becc)) } else { (rgb(0xffffff), rgb(0x7aa7ff), rgb(0x5a6578)) };
    let center = 16.0f32;
    let radius = 10.0f32;
    let half = 2.0f32; // trait de 4 pixels
    // Arc à dessiner : départ et étendue en degrés (sens des aiguilles, 0 = à droite, -90 = en haut).
    let (start, sweep) = if look.count == 0 {
        (-90.0f32, 250.0f32)
    } else if let Some(p) = look.percent {
        (-90.0, (p as f32 * 3.6).max(10.0))
    } else {
        ((look.phase * 40 % 360) as f32, 110.0)
    };
    let rad = |d: f32| d.to_radians();
    let a0 = (center + radius * rad(start).cos(), center + radius * rad(start).sin());
    let a1 = (center + radius * rad(start + sweep).cos(), center + radius * rad(start + sweep).sin());
    // Chiffre(s) au centre quand il y a plusieurs tâches.
    let text: Vec<char> = if look.count > 9 { vec!['9', '+'] } else if look.count > 1 { look.count.to_string().chars().collect() } else { vec![] };
    let (gh, gw, gap) = if text.len() > 1 { (9.0f32, 4.6f32, 2.2f32) } else { (11.0, 6.4, 0.0) };
    let total_w = text.len() as f32 * gw + (text.len().saturating_sub(1)) as f32 * gap;
    let (tx0, ty0) = (center - total_w / 2.0, center - gh / 2.0);
    let sw = if text.len() > 1 { 0.95f32 } else { 1.2 }; // demi-épaisseur du trait des chiffres
    let dot_r = if look.count == 0 { 4.0f32 } else { 3.5 };

    let mut out = vec![0u8; SIZE * SIZE * 4];
    for y in 0..SIZE {
        for x in 0..SIZE {
            let (mut r, mut g, mut b, mut a) = (0.0f32, 0.0f32, 0.0f32, 0.0f32);
            for sy in 0..SUB {
                for sx in 0..SUB {
                    let px = x as f32 + (sx as f32 + 0.5) / SUB as f32;
                    let py = y as f32 + (sy as f32 + 0.5) / SUB as f32;
                    let (dx, dy) = (px - center, py - center);
                    let d = (dx * dx + dy * dy).sqrt();
                    let on_ring = (d - radius).abs() <= half;
                    let mut col: Option<Rgb> = None;
                    if on_ring {
                        col = Some(track);
                        let ang = dy.atan2(dx).to_degrees();
                        let rel = (ang - start).rem_euclid(360.0);
                        let in_arc = rel <= sweep || seg(px, py, a0, a0) <= half || seg(px, py, a1, a1) <= half;
                        if in_arc {
                            col = Some(accent);
                        }
                    } else if seg(px, py, a0, a0) <= half || seg(px, py, a1, a1) <= half {
                        col = Some(accent);
                    }
                    if text.is_empty() {
                        if d <= dot_r {
                            col = Some(accent);
                        }
                    } else {
                        for (i, c) in text.iter().enumerate() {
                            let ox = tx0 + i as f32 * (gw + gap);
                            for (p, q) in glyph(*c) {
                                let pa = (ox + p.0 * gw, ty0 + p.1 * gh);
                                let pb = (ox + q.0 * gw, ty0 + q.1 * gh);
                                if seg(px, py, pa, pb) <= sw {
                                    col = Some(fg);
                                }
                            }
                        }
                    }
                    if let Some(c) = col {
                        r += c.0;
                        g += c.1;
                        b += c.2;
                        a += 1.0;
                    }
                }
            }
            let n = (SUB * SUB) as f32;
            let i = (y * SIZE + x) * 4;
            if a > 0.0 {
                out[i] = (r / a).round() as u8;
                out[i + 1] = (g / a).round() as u8;
                out[i + 2] = (b / a).round() as u8;
                out[i + 3] = (a / n * 255.0).round() as u8;
            }
        }
    }
    out
}

/// Vrai quand la barre des tâches de Windows est claire (réglage « SystemUsesLightTheme »).
#[cfg(windows)]
pub fn taskbar_is_light() -> bool {
    use windows_sys::Win32::System::Registry::{HKEY_CURRENT_USER, RRF_RT_REG_DWORD, RegGetValueW};
    let key: Vec<u16> = "Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize\0".encode_utf16().collect();
    let name: Vec<u16> = "SystemUsesLightTheme\0".encode_utf16().collect();
    let mut v: u32 = 0;
    let mut n: u32 = 4;
    let rc = unsafe { RegGetValueW(HKEY_CURRENT_USER, key.as_ptr(), name.as_ptr(), RRF_RT_REG_DWORD, std::ptr::null_mut(), &mut v as *mut u32 as *mut _, &mut n) };
    rc == 0 && v == 1
}

#[cfg(test)]
mod tests {
    use super::*;

    fn look(count: usize, percent: Option<f64>) -> Look {
        Look { count, percent, phase: 0, light: false }
    }

    #[test]
    fn background_is_transparent() {
        for l in [look(0, None), look(1, None), look(3, Some(40.0)), look(12, None)] {
            let px = render(l);
            assert_eq!(px.len(), 32 * 32 * 4);
            for (x, y) in [(0, 0), (31, 0), (0, 31), (31, 31), (1, 16), (30, 16)] {
                assert_eq!(px[(y * 32 + x) * 4 + 3], 0, "coin ({x},{y}) doit être transparent");
            }
        }
    }

    #[test]
    fn rotation_moves_the_arc_and_count_changes_the_center() {
        let a = render(Look { phase: 0, ..look(1, None) });
        let b = render(Look { phase: 3, ..look(1, None) });
        assert_ne!(a, b);
        assert_ne!(render(look(2, None)), render(look(3, None)));
        assert_ne!(render(look(0, None)), render(look(1, None)));
    }
}
