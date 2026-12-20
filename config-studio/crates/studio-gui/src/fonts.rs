//! System CJK & monospace font probing and registration for `egui`.
//!
//! Uses OS-installed fonts directly so the binary stays compact without bundling
//! large embedded font blobs while rendering Chinese and monospace code cleanly.
//!
//! Authored by DNTOF.

use std::fs;
use std::path::{Path, PathBuf};

use eframe::egui;

const CJK_FONT_KEY: &str = "system_cjk";
const MONO_FONT_KEY: &str = "system_mono";
const LATIN_FALLBACK_KEY: &str = "system_latin";

fn candidate_cjk_paths() -> &'static [&'static str] {
    #[cfg(target_os = "windows")]
    {
        &[
            r"C:\Windows\Fonts\msyh.ttc",
            r"C:\Windows\Fonts\msyh.ttf",
            r"C:\Windows\Fonts\simhei.ttf",
            r"C:\Windows\Fonts\simsun.ttc",
            r"C:\Windows\Fonts\Deng.ttf",
        ]
    }

    #[cfg(target_os = "macos")]
    {
        &[
            "/System/Library/Fonts/PingFang.ttc",
            "/System/Library/Fonts/STHeiti Light.ttc",
        ]
    }

    #[cfg(all(not(target_os = "windows"), not(target_os = "macos")))]
    {
        &[
            "/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc",
            "/usr/share/fonts/noto-cjk/NotoSansCJK-Regular.ttc",
            "/usr/share/fonts/truetype/wqy/wqy-microhei.ttc",
            "/usr/share/fonts/truetype/wqy/wqy-zenhei.ttc",
            "/usr/share/fonts/truetype/noto/NotoSansCJK-Regular.ttc",
            "/usr/share/fonts/truetype/droid/DroidSansFallbackFull.ttf",
        ]
    }
}

fn candidate_mono_paths() -> &'static [&'static str] {
    #[cfg(target_os = "windows")]
    {
        &[
            r"C:\Windows\Fonts\consola.ttf",
            r"C:\Windows\Fonts\lucon.ttf",
            r"C:\Windows\Fonts\cour.ttf",
        ]
    }

    #[cfg(target_os = "macos")]
    {
        &[
            "/System/Library/Fonts/Menlo.ttc",
            "/System/Library/Fonts/SFNSMono.ttf",
        ]
    }

    #[cfg(all(not(target_os = "windows"), not(target_os = "macos")))]
    {
        &[
            "/usr/share/fonts/truetype/dejavu/DejaVuSansMono.ttf",
            "/usr/share/fonts/truetype/liberation/LiberationMono-Regular.ttf",
            "/usr/share/fonts/truetype/ubuntu/UbuntuMono-R.ttf",
        ]
    }
}

fn candidate_latin_paths() -> &'static [&'static str] {
    #[cfg(target_os = "windows")]
    {
        &[
            r"C:\Windows\Fonts\segoeui.ttf",
            r"C:\Windows\Fonts\arial.ttf",
        ]
    }

    #[cfg(target_os = "macos")]
    {
        &["/System/Library/Fonts/SFNS.ttf", "/System/Library/Fonts/Helvetica.ttc"]
    }

    #[cfg(all(not(target_os = "windows"), not(target_os = "macos")))]
    {
        &[
            "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
            "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf",
        ]
    }
}

fn read_first_font(candidates: &[&str]) -> Option<(PathBuf, Vec<u8>)> {
    for raw_path in candidates {
        let path = Path::new(raw_path);
        if !path.is_file() {
            continue;
        }
        if let Ok(bytes) = fs::read(path) {
            if !bytes.is_empty() {
                return Some((path.to_path_buf(), bytes));
            }
        }
    }
    None
}

/// Probes common system CJK, monospace, and Latin font files and registers them
/// into `Proportional` and `Monospace` font families.
pub fn install_cjk_fonts(ctx: &egui::Context) -> Option<PathBuf> {
    let cjk = read_first_font(candidate_cjk_paths());
    let mono = read_first_font(candidate_mono_paths());
    let latin = read_first_font(candidate_latin_paths());

    if cjk.is_none() && mono.is_none() && latin.is_none() {
        return None;
    }

    let mut fonts = egui::FontDefinitions::empty();
    let mut primary_path = None;

    if let Some((path, bytes)) = cjk {
        primary_path = Some(path);
        fonts
            .font_data
            .insert(CJK_FONT_KEY.to_owned(), egui::FontData::from_owned(bytes));
        fonts
            .families
            .entry(egui::FontFamily::Proportional)
            .or_default()
            .push(CJK_FONT_KEY.to_owned());
    }

    if let Some((path, bytes)) = latin {
        if primary_path.is_none() {
            primary_path = Some(path);
        }
        fonts
            .font_data
            .insert(LATIN_FALLBACK_KEY.to_owned(), egui::FontData::from_owned(bytes));
        fonts
            .families
            .entry(egui::FontFamily::Proportional)
            .or_default()
            .push(LATIN_FALLBACK_KEY.to_owned());
    }

    if let Some((path, bytes)) = mono {
        if primary_path.is_none() {
            primary_path = Some(path);
        }
        fonts
            .font_data
            .insert(MONO_FONT_KEY.to_owned(), egui::FontData::from_owned(bytes));
        fonts
            .families
            .entry(egui::FontFamily::Monospace)
            .or_default()
            .push(MONO_FONT_KEY.to_owned());
    }

    if fonts.font_data.contains_key(CJK_FONT_KEY) {
        fonts
            .families
            .entry(egui::FontFamily::Monospace)
            .or_default()
            .push(CJK_FONT_KEY.to_owned());
    } else if fonts.font_data.contains_key(LATIN_FALLBACK_KEY) {
        fonts
            .families
            .entry(egui::FontFamily::Monospace)
            .or_default()
            .push(LATIN_FALLBACK_KEY.to_owned());
    }

    ctx.set_fonts(fonts);
    primary_path
}
