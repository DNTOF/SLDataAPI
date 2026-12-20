// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

use eframe::egui::IconData;

const SETUP_ICO: &[u8] = include_bytes!("../../../assets/icons/setup.ico");

pub fn window_icon() -> IconData {
    decode_ico(SETUP_ICO).unwrap_or(IconData {
        rgba: vec![0, 0, 0, 255],
        width: 1,
        height: 1,
    })
}

fn decode_ico(data: &[u8]) -> Option<IconData> {
    if data.len() < 6 {
        return None;
    }
    let count = u16::from_le_bytes(data[4..6].try_into().ok()?) as usize;
    let mut best: Option<(u32, usize, usize)> = None;
    for i in 0..count {
        let off = 6 + i * 16;
        if data.len() < off + 16 {
            return None;
        }
        let width = match data[off] {
            0 => 256,
            value => value as u32,
        };
        let bytes = u32::from_le_bytes(data[off + 8..off + 12].try_into().ok()?) as usize;
        let start = u32::from_le_bytes(data[off + 12..off + 16].try_into().ok()?) as usize;
        let score = if width == 32 { 1000 } else { width };
        if best.map(|item| score > item.0).unwrap_or(true) {
            best = Some((score, start, bytes));
        }
    }
    let (_, start, bytes) = best?;
    let image = data.get(start..start + bytes)?;
    decode_bmp(image)
}

fn decode_bmp(image: &[u8]) -> Option<IconData> {
    if image.len() < 40 {
        return None;
    }
    let width = i32::from_le_bytes(image[4..8].try_into().ok()?) as u32;
    let height_raw = i32::from_le_bytes(image[8..12].try_into().ok()?);
    let height = (height_raw / 2) as u32;
    let bit_count = u16::from_le_bytes(image[14..16].try_into().ok()?);
    if bit_count != 32 || width == 0 || height == 0 {
        return None;
    }
    let pixel_off = 40;
    let row_bytes = (width * 4) as usize;
    let mut rgba = vec![0u8; (width * height * 4) as usize];
    for y in 0..height {
        let src_y = height - 1 - y;
        let src = pixel_off + (src_y as usize) * row_bytes;
        let dst = (y * width * 4) as usize;
        for x in 0..width as usize {
            let i = src + x * 4;
            let o = dst + x * 4;
            rgba[o] = *image.get(i + 2)?;
            rgba[o + 1] = *image.get(i + 1)?;
            rgba[o + 2] = *image.get(i)?;
            rgba[o + 3] = *image.get(i + 3)?;
        }
    }
    Some(IconData {
        rgba,
        width,
        height,
    })
}
