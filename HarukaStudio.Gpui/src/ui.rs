use gpui::{prelude::*, *};
use std::borrow::Cow;

pub const TITLE: u32 = 0x1d1d21;
pub const TABS: u32 = 0x1f1f25;
pub const PANEL: u32 = 0x26262c;
pub const INPUT: u32 = 0x26262b;
pub const BG: u32 = 0x323237;
pub const STRIPE: u32 = 0x36363b;
pub const HOVER: u32 = 0x39393f;
pub const RAISED: u32 = 0x3b3b40;
pub const ACTIVE: u32 = 0x3e3e44;
pub const BORDER: u32 = 0x4e4e52;
pub const TEXT: u32 = 0xe6e6e6;
pub const SECONDARY: u32 = 0xcbcbcc;
pub const MUTED: u32 = 0xa7a7a8;
pub const ACCENT: u32 = 0xf6c86d;
pub const SELECTED: u32 = 0x514737;

pub fn entrance(milliseconds: u64) -> Animation {
    // The Vue stylesheet's cubic-bezier(.2, .7, .2, 1).
    Animation::new(std::time::Duration::from_millis(milliseconds)).with_easing(|time| {
        if time == 0. || time == 1. {
            return time;
        }
        let bezier = |t: f32, a: f32, b: f32| {
            let u = 1. - t;
            3. * u * u * t * a + 3. * u * t * t * b + t * t * t
        };
        let (mut low, mut high) = (0., 1.);
        for _ in 0..12 {
            let t = (low + high) * 0.5;
            if bezier(t, 0.2, 0.2) < time {
                low = t;
            } else {
                high = t;
            }
        }
        bezier((low + high) * 0.5, 0.7, 1.)
    })
}

pub fn checkbox(checked: bool) -> Div {
    div()
        .size(px(13.))
        .flex_none()
        .rounded(px(2.))
        .border_1()
        .border_color(rgb(if checked { ACCENT } else { MUTED }))
        .bg(rgb(if checked { ACCENT } else { RAISED }))
        .flex()
        .items_center()
        .justify_center()
        .when(checked, |d| d.child(icon("check", 11., TITLE)))
}

pub struct StudioIcons;
impl AssetSource for StudioIcons {
    fn load(&self, path: &str) -> Result<Option<Cow<'static, [u8]>>> {
        let bytes: &'static [u8] = match path {
            "check" => include_bytes!("icons/check.svg"),
            "file" => include_bytes!("icons/file.svg"),
            "folder" => include_bytes!("icons/folder.svg"),
            "browser" => include_bytes!("icons/browser.svg"),
            "export" => include_bytes!("icons/export.svg"),
            "stack" => include_bytes!("icons/stack.svg"),
            "settings" => include_bytes!("icons/settings.svg"),
            "preview" => include_bytes!("icons/preview.svg"),
            "dump" => include_bytes!("icons/dump.svg"),
            "explorer" => include_bytes!("icons/explorer.svg"),
            "tree-folder" => include_bytes!("icons/tree-folder.svg"),
            "tree-image" => include_bytes!("icons/tree-image.svg"),
            "tree-cube" => include_bytes!("icons/tree-cube.svg"),
            "tree-audio" => include_bytes!("icons/tree-audio.svg"),
            "tree-animation" => include_bytes!("icons/tree-animation.svg"),
            "tree-file" => include_bytes!("icons/tree-file.svg"),
            "tree-search" => include_bytes!("icons/tree-search.svg"),
            "welcome" => include_bytes!("icons/welcome.svg"),
            "logo" => include_bytes!("../../HarukaStudio.Desktop/Resources/as.png"),
            _ => return Ok(None),
        };
        Ok(Some(Cow::Borrowed(bytes)))
    }
    fn list(&self, _: &str) -> Result<Vec<SharedString>> {
        Ok(vec![])
    }
}
pub fn icon(name: &'static str, size: f32, color: u32) -> Svg {
    svg()
        .path(name)
        .size(px(size))
        .flex_none()
        .text_color(rgb(color))
}
pub fn asset_icon(kind: &str) -> Svg {
    let (name, color) = match kind {
        "Folder" => ("tree-folder", ACCENT),
        "Sprite" | "Texture2D" | "Texture" | "Material" => ("tree-image", SECONDARY),
        "GameObject" | "Mesh" | "Transform" => ("tree-cube", SECONDARY),
        "AudioClip" => ("tree-audio", SECONDARY),
        "AnimationClip" | "Animator" => ("tree-animation", SECONDARY),
        _ => ("tree-file", MUTED),
    };
    icon(name, 14., color)
}
pub fn bar(height: f32, color: u32) -> Div {
    div()
        .flex()
        .items_center()
        .flex_none()
        .h(px(height))
        .bg(rgb(color))
}
pub fn note(text: impl Into<SharedString>) -> Div {
    div()
        .px(px(10.))
        .py(px(12.))
        .text_color(rgb(MUTED))
        .child(text.into())
}

struct Tooltip(SharedString);
impl Render for Tooltip {
    fn render(&mut self, _: &mut Window, _: &mut Context<Self>) -> impl IntoElement {
        div()
            .px(px(6.))
            .py(px(3.))
            .bg(rgb(PANEL))
            .border_1()
            .border_color(rgb(BORDER))
            .rounded(px(3.))
            .text_size(px(12.))
            .text_color(rgb(TEXT))
            .child(self.0.clone())
    }
}
pub fn tip(label: &str, cx: &mut App) -> AnyView {
    cx.new(|_| Tooltip(label.to_owned().into())).into()
}
