// Only data types are needed by the existing D3D readback and crop modules.
// Keep their import paths without linking a Rust GUI or renderer.
extern crate self as pulse_ui;
pub mod egui {
    pub use ecolor::Color32;
    pub use emath::{Pos2, Rect, Vec2, pos2, vec2};

    pub struct ColorImage {
        pub size: [usize; 2],
        pub pixels: Vec<Color32>,
    }
    impl ColorImage {
        pub fn new(size: [usize; 2], pixels: Vec<Color32>) -> Self {
            Self { size, pixels }
        }
    }
}

#[path = r"..\..\..\src\feed.rs"]
pub mod feed;
#[path = r"..\..\..\src\geometry.rs"]
pub mod geometry;
pub mod source;
#[path = r"..\..\..\src\wgc.rs"]
pub mod wgc;
