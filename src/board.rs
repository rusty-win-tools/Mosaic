use crate::{geometry::Region, source::Source};
use serde::{Deserialize, Serialize};

pub const MAX_TILES: usize = 12;
pub const MAX_LAYOUTS: usize = 24;

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
pub struct Tile {
    pub source: Source,
    pub label: String,
    pub crop: Region,
    pub place: Region,
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
pub struct Layout {
    pub name: String,
    pub tiles: Vec<Tile>,
    pub columns: Option<usize>,
    pub snap: bool,
}

impl Layout {
    pub fn new(name: String) -> Self {
        Self {
            name,
            tiles: vec![],
            columns: Some(0),
            snap: false,
        }
    }

    pub fn grid(&mut self, columns: usize) {
        self.columns = Some(columns);
        let n = self.tiles.len();
        for (i, tile) in self.tiles.iter_mut().enumerate() {
            tile.place = Region::cell(i, n, columns);
        }
    }

    pub fn push(&mut self, mut tile: Tile) -> usize {
        let i = self.tiles.len();
        let offset = 0.06 * (i % 8) as f32;
        tile.place = Region {
            left: offset,
            top: offset,
            right: offset + 0.5,
            bottom: offset + 0.5,
        };
        self.tiles.push(tile);
        if let Some(columns) = self.columns {
            self.grid(columns);
        }
        i
    }

    pub fn remove(&mut self, i: usize) {
        self.tiles.remove(i);
        if let Some(columns) = self.columns {
            self.grid(columns);
        }
    }
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
pub struct Book {
    version: u8,
    pub active: usize,
    pub layouts: Vec<Layout>,
}

impl Default for Book {
    fn default() -> Self {
        Self {
            version: 1,
            active: 0,
            layouts: vec![Layout::new("My dashboard".into())],
        }
    }
}

impl Book {
    pub fn current(&self) -> &Layout {
        &self.layouts[self.active]
    }
    pub fn current_mut(&mut self) -> &mut Layout {
        &mut self.layouts[self.active]
    }

    pub fn valid(&self) -> bool {
        self.version == 1
            && self.active < self.layouts.len()
            && self.layouts.len() <= MAX_LAYOUTS
            && self.layouts.iter().all(|l| {
                !l.name.trim().is_empty()
                    && l.name.chars().count() <= 48
                    && l.columns.is_none_or(|n| n <= 4)
                    && l.tiles.len() <= MAX_TILES
                    && l.tiles.iter().all(|tile| {
                        tile.crop.valid()
                            && tile.place.valid()
                            && tile.label.chars().count() <= 80
                            && tile.source.title.chars().count() <= 512
                            && tile.source.app.chars().count() <= 1024
                    })
            })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn tile() -> Tile {
        let source = serde_json::from_str(
            r#"{
            "key":{"hwnd":123,"pid":456,"tid":789,"created":4075},
            "title":"Synthetic chart", "app":"chart.exe"
        }"#,
        )
        .unwrap();
        Tile {
            source,
            label: "Sales".into(),
            crop: Region {
                left: 0.5,
                ..Region::FULL
            },
            place: Region::FULL,
        }
    }

    #[test]
    fn restoring_multiple_regions_preserves_crops_and_manual_placement() {
        let mut book = Book::default();
        let layout = book.current_mut();
        layout.push(tile());
        layout.push(tile());
        assert_eq!(layout.tiles[0].place.right, 0.5);
        layout.columns = None;
        layout.tiles[0].crop.left = 0.25;
        let custom = layout.tiles[0].place;
        layout.remove(1);
        layout.push(tile());
        let restored: Book = serde_json::from_slice(&serde_json::to_vec(&book).unwrap()).unwrap();
        assert!(restored.valid());
        let tiles = &restored.current().tiles;
        assert_eq!(tiles[0].place, custom);
        assert_eq!(tiles[0].source.key, tiles[1].source.key);
        assert_ne!(tiles[0].crop, tiles[1].crop);
        assert_eq!(restored, book);
    }

    #[test]
    fn rejects_corrupt_state_instead_of_showing_full_window() {
        let mut book = Book::default();
        book.current_mut().push(tile());
        book.current_mut().tiles[0].crop.right = 0.;
        assert!(!book.valid());
        book.current_mut().tiles.clear();
        book.active = 8;
        assert!(!book.valid());
    }

    #[test]
    fn pointer_grip_resizes_and_body_moves_without_touching_source_crop() {
        use crate::{dashboard::Dashboard, editor::Pictures};
        use pulse_ui::egui::*;
        let ctx = Context::default();
        let t = pulse_ui::Palette::new(false, "Mosaic");
        pulse_ui::fonts(&ctx);
        t.apply(&ctx, false);
        let mut book = Book::default();
        book.current_mut().push(tile());
        let mut dashboard = Dashboard::default();
        let mut frame = |book: &mut Book, events| {
            let input = RawInput {
                screen_rect: Some(Rect::from_min_size(Pos2::ZERO, vec2(760., 540.))),
                events,
                ..Default::default()
            };
            let _ = ctx.run(input, |ctx| {
                pulse_ui::body(t).show(ctx, |ui| {
                    dashboard.show(ui, t, book, &Pictures::default(), true);
                });
            });
            ctx.read_response(Id::new(("tile", 0usize))).unwrap().rect
        };
        let mut rect = frame(&mut book, vec![]);
        let button = |pos, pressed| Event::PointerButton {
            pos,
            button: PointerButton::Primary,
            pressed,
            modifiers: Modifiers::NONE,
        };
        for (resize, delta) in [(true, vec2(-145., -91.)), (false, vec2(63., 40.))] {
            let start = if resize {
                rect.max - vec2(7., 7.)
            } else {
                rect.center()
            };
            frame(
                &mut book,
                vec![Event::PointerMoved(start), button(start, true)],
            );
            frame(&mut book, vec![Event::PointerMoved(start + delta)]);
            rect = frame(&mut book, vec![button(start + delta, false)]);
        }
        let moved = &book.current().tiles[0];
        assert!(moved.place.left > 0. && moved.place.top > 0.);
        assert!(moved.place.right < 1. && moved.place.bottom < 1.);
        assert_eq!(moved.crop, tile().crop);
        assert_eq!(book.current().columns, None);
    }
}
