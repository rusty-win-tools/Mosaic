use anyhow::{Context, Result, bail, ensure};
use base64::{Engine as _, engine::general_purpose::STANDARD};
use rusty_mosaic_engine::{
    egui::vec2,
    feed::{Feed, Feeds, Targets, Worker},
    geometry::Region,
    source::{self, Source},
    wgc::Image,
};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::{
    fs,
    io::{ErrorKind, Read},
    path::Path,
    sync::{Arc, Mutex},
    time::{Duration, Instant, SystemTime, UNIX_EPOCH},
};
use windows_sys::Win32::{
    Foundation::FILETIME,
    System::{
        SystemInformation::{GlobalMemoryStatusEx, MEMORYSTATUSEX},
        Threading::GetSystemTimes,
    },
};

const LIMIT: usize = 4 * 1024 * 1024;
const MAX_TILES: usize = 12;

fn enabled() -> bool {
    true
}
fn font_size() -> u8 {
    18
}

#[derive(Debug, Default, Clone, Copy, Serialize, Deserialize)]
enum Tone {
    #[default]
    Normal,
    Accent,
    Green,
    Orange,
}

#[derive(Debug, Default, Clone, Copy, Serialize, Deserialize)]
enum Metric {
    #[default]
    Both,
    Cpu,
    Memory,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(tag = "kind")]
enum Content {
    Window {
        crop: Region,
        #[serde(skip)]
        source: Option<Source>,
        #[serde(default, skip_serializing_if = "Option::is_none")]
        saved: Option<Source>,
    },
    Clock {
        utc: bool,
        twelve: bool,
        #[serde(default = "enabled")]
        date: bool,
        #[serde(default = "enabled", rename = "showSeconds")]
        show_seconds: bool,
    },
    Countdown {
        seconds: u64,
        remaining: u64,
        deadline: Option<u64>,
    },
    Note {
        text: String,
        #[serde(default = "font_size")]
        size: u8,
        #[serde(default)]
        tone: Tone,
    },
    System {
        #[serde(default)]
        metric: Metric,
        #[serde(default)]
        capacity: bool,
    },
}

#[derive(Debug, Clone, Serialize, Deserialize)]
struct Tile {
    label: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    place: Option<Region>,
    #[serde(flatten)]
    content: Content,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
struct Layout {
    name: String,
    columns: Option<usize>,
    #[serde(default)]
    snap: bool,
    tiles: Vec<Tile>,
}

impl Layout {
    fn placement(&self, index: usize) -> Region {
        if let Some(columns) = self.columns {
            Region::cell(index, self.tiles.len(), columns)
        } else {
            self.tiles[index].place.unwrap_or(Region::FULL)
        }
    }

    fn freeform(&mut self) {
        if let Some(columns) = self.columns.take() {
            let count = self.tiles.len();
            for (i, tile) in self.tiles.iter_mut().enumerate() {
                tile.place = Some(Region::cell(i, count, columns));
            }
        }
    }

    fn insertion(&self) -> Option<Region> {
        self.columns.is_none().then(|| {
            let offset = 0.06 * (self.tiles.len() % 8) as f32;
            Region {
                left: offset,
                top: offset,
                right: offset + 0.5,
                bottom: offset + 0.5,
            }
        })
    }

    fn diagram(&self) -> Value {
        let rects: Vec<_> = (0..self.tiles.len()).map(|i| self.placement(i)).collect();
        json!({"grid":self.columns.is_some(),"rects":rects})
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
struct Book {
    active: usize,
    layouts: Vec<Layout>,
}

impl Default for Book {
    fn default() -> Self {
        Self {
            active: 0,
            layouts: vec![Layout {
                name: "My dashboard".into(),
                columns: Some(0),
                snap: false,
                tiles: vec![],
            }],
        }
    }
}

fn text<'a>(r: &'a Value, key: &str) -> Result<&'a str> {
    r[key].as_str().with_context(|| format!("Missing {key}"))
}

fn label(name: &str, max: usize) -> Result<()> {
    ensure!(
        !name.trim().is_empty() && name.chars().count() <= max && !name.contains(char::is_control),
        "Use a name of 1–{max} visible characters."
    );
    Ok(())
}

fn index(r: &Value, max: usize) -> Result<usize> {
    let i: usize = serde_json::from_value(r["index"].clone())?;
    ensure!(i < max, "That item is no longer available.");
    Ok(i)
}

impl Book {
    fn current(&self) -> &Layout {
        &self.layouts[self.active]
    }
    fn validate(&self) -> Result<()> {
        ensure!(
            self.active < self.layouts.len() && self.layouts.len() <= 24,
            "Choose up to 24 layouts."
        );
        for layout in &self.layouts {
            label(&layout.name, 48)?;
            ensure!(
                layout.columns.is_none_or(|n| n <= 4) && layout.tiles.len() <= MAX_TILES,
                "Use up to four columns and 12 tiles."
            );
            for tile in &layout.tiles {
                label(&tile.label, 80)?;
                ensure!(
                    layout.columns.is_some() || tile.place.is_some_and(Region::valid),
                    "Tile placement is outside this layout."
                );
                match &tile.content {
                    Content::Note { text, size, .. } => ensure!(
                        !text.trim().is_empty()
                            && text.chars().count() <= 2000
                            && (12..=40).contains(size),
                        "Limit notes to 2,000 characters and sizes 12–40."
                    ),
                    Content::Window { crop, saved, .. } => {
                        ensure!(crop.valid(), "Choose a valid crop inside the window.");
                        ensure!(
                            saved
                                .as_ref()
                                .is_none_or(|s| s.title.chars().count() <= 512
                                    && s.app.chars().count() <= 1024),
                            "Invalid saved source identity."
                        )
                    }
                    Content::Countdown {
                        seconds,
                        remaining,
                        deadline,
                    } => ensure!(
                        (1..86400).contains(seconds)
                            && *remaining <= seconds * 1000
                            && deadline.is_none_or(|v| v <= 253402300799999),
                        "Choose a duration from 1 to 86,399 seconds."
                    ),
                    _ => {}
                }
            }
        }
        Ok(())
    }

    fn targets(&self) -> Targets {
        self.current()
            .tiles
            .iter()
            .filter_map(|t| match &t.content {
                Content::Window {
                    source: Some(source),
                    crop,
                    ..
                } => Some((source.key, *crop)),
                _ => None,
            })
            .collect()
    }

    fn edit(&mut self, r: &Value, source: Option<Source>, now: u64) -> Result<()> {
        let op = text(r, "op")?;
        let layout = &mut self.layouts[self.active];
        match op {
            "new" | "copyLayout" | "rename" => {
                let name = text(r, "name")?.trim();
                label(name, 48)?;
                let selected = if r["index"].is_null() {
                    self.active
                } else {
                    index(r, self.layouts.len())?
                };
                ensure!(
                    !self
                        .layouts
                        .iter()
                        .enumerate()
                        .any(|(i, l)| (op != "rename" || i != selected)
                            && l.name.to_lowercase() == name.to_lowercase()),
                    "Use a unique layout name."
                );
                if op == "rename" {
                    self.layouts[selected].name = name.into();
                } else {
                    ensure!(self.layouts.len() < 24, "Use up to 24 layouts.");
                    let mut next = if op == "new" {
                        Layout {
                            name: name.into(),
                            columns: Some(0),
                            snap: false,
                            tiles: vec![],
                        }
                    } else {
                        self.layouts[selected].clone()
                    };
                    next.name = name.into();
                    self.active = self.layouts.len();
                    self.layouts.push(next);
                }
            }
            "open" => self.active = index(r, self.layouts.len())?,
            "deleteLayout" => {
                ensure!(self.layouts.len() > 1, "Keep at least one layout.");
                let i = index(r, self.layouts.len())?;
                self.layouts.remove(i);
                if i < self.active {
                    self.active -= 1;
                }
                self.active = self.active.min(self.layouts.len() - 1);
            }
            "grid" => {
                if r["columns"].is_null() {
                    layout.freeform();
                } else {
                    layout.columns = Some(serde_json::from_value(r["columns"].clone())?);
                    for tile in &mut layout.tiles {
                        tile.place = None;
                    }
                }
            }
            "snap" => layout.snap = r["snap"].as_bool().context("Choose a snap setting.")?,
            "drag" => {
                let i = index(r, layout.tiles.len())?;
                let [dx, dy]: [f32; 2] = serde_json::from_value(r["delta"].clone())?;
                ensure!(dx.is_finite() && dy.is_finite(), "Choose a valid movement.");
                layout.freeform();
                let place = layout.placement(i);
                layout.tiles[i].place =
                    Some(place.drag(vec2(dx, dy), r["resize"] == true, layout.snap));
            }
            "saveTile" => {
                let old = if r["index"].is_null() {
                    None
                } else {
                    Some(index(r, layout.tiles.len())?)
                };
                let label = text(r, "label")?.trim().to_owned();
                let previous = old.map(|i| &layout.tiles[i].content);
                let content = match text(r, "kind")? {
                    "Window" => {
                        let source = source.or_else(|| match previous {
                            Some(Content::Window { source, .. }) => source.clone(),
                            _ => None,
                        });
                        ensure!(source.is_some(), "Select an available source window.");
                        Content::Window {
                            saved: if r["remember"] == true {
                                source.clone()
                            } else {
                                None
                            },
                            source,
                            crop: serde_json::from_value(r["crop"].clone())?,
                        }
                    }
                    "Note" => {
                        let note = text(r, "text")?;
                        ensure!(!note.trim().is_empty(), "Enter note text.");
                        Content::Note {
                            text: note.into(),
                            size: serde_json::from_value::<Option<u8>>(r["size"].clone())?
                                .unwrap_or_else(font_size),
                            tone: serde_json::from_value::<Option<Tone>>(r["tone"].clone())?
                                .unwrap_or_default(),
                        }
                    }
                    "Clock" => Content::Clock {
                        utc: r["utc"] == true,
                        twelve: r["twelve"] == true,
                        date: r["date"] != false,
                        show_seconds: r["showSeconds"] != false,
                    },
                    "System" => Content::System {
                        metric: serde_json::from_value::<Option<Metric>>(r["metric"].clone())?
                            .unwrap_or_default(),
                        capacity: r["capacity"] == true,
                    },
                    "Countdown" => {
                        let seconds = r["seconds"].as_u64().context("Use whole seconds.")?;
                        match previous {
                            Some(c @ Content::Countdown { seconds: s, .. }) if seconds == *s => {
                                c.clone()
                            }
                            _ => Content::Countdown {
                                seconds,
                                remaining: seconds.saturating_mul(1000),
                                deadline: None,
                            },
                        }
                    }
                    _ => bail!("Choose a tile type."),
                };
                let place = old.map_or_else(|| layout.insertion(), |i| layout.tiles[i].place);
                let tile = Tile {
                    label,
                    content,
                    place,
                };
                if let Some(i) = old {
                    layout.tiles[i] = tile;
                } else {
                    layout.tiles.push(tile);
                }
            }
            "remove" | "duplicate" | "earlier" | "later" | "front" | "back" | "reset"
            | "toggle" => {
                let n = layout.tiles.len();
                let i = index(r, n)?;
                match op {
                    "remove" => {
                        layout.tiles.remove(i);
                    }
                    "duplicate" => {
                        let mut tile = layout.tiles[i].clone();
                        tile.place = layout.insertion();
                        if let Content::Countdown {
                            seconds,
                            remaining,
                            deadline,
                        } = &mut tile.content
                        {
                            *remaining = *seconds * 1000;
                            *deadline = None;
                        }
                        layout.tiles.insert(i + 1, tile);
                    }
                    "earlier" => layout.tiles.swap(i, i.saturating_sub(1)),
                    "later" => layout.tiles.swap(i, (i + 1).min(n - 1)),
                    "front" | "back" => {
                        layout.freeform();
                        let tile = layout.tiles.remove(i);
                        layout
                            .tiles
                            .insert(if op == "front" { n - 1 } else { 0 }, tile);
                    }
                    _ => {
                        let Content::Countdown {
                            seconds,
                            remaining,
                            deadline,
                        } = &mut layout.tiles[i].content
                        else {
                            bail!("Select a countdown.")
                        };
                        let duration = *seconds * 1000;
                        if op == "reset" {
                            *remaining = duration;
                            *deadline = None;
                        } else if let Some(end) = *deadline
                            && end > now
                        {
                            *remaining = (end - now).min(duration);
                            *deadline = None;
                        } else {
                            let left = if deadline.is_some() || *remaining == 0 {
                                duration
                            } else {
                                *remaining
                            };
                            *deadline = Some(now.saturating_add(left));
                        }
                    }
                }
            }
            _ => bail!("Unknown Mosaic command."),
        }
        self.validate()
    }
}

fn read(file: &Path) -> Result<Option<Vec<u8>>> {
    let mut data = vec![];
    match fs::File::open(file) {
        Ok(f) => f.take((LIMIT + 1) as u64).read_to_end(&mut data)?,
        Err(e) if e.kind() == ErrorKind::NotFound => return Ok(None),
        Err(e) => return Err(e.into()),
    };
    ensure!(data.len() <= LIMIT, "Layouts exceed 4 MiB.");
    Ok(Some(data))
}

fn pixels(image: &Image, crop: Region, [max_width, max_height]: [usize; 2]) -> Option<Value> {
    let rect = crop.pixels(image.window, false)?;
    if !image.area.includes(rect) {
        return None;
    }
    let scale = (max_width as f32 / rect.w as f32)
        .min(max_height as f32 / rect.h as f32)
        .min(1.);
    let width = (rect.w as f32 * scale).round().max(1.) as usize;
    let height = (rect.h as f32 * scale).round().max(1.) as usize;
    let mut bytes = Vec::with_capacity(width * height * 4);
    for y in 0..height {
        let row = (rect.y - image.area.y + y * rect.h / height) * image.area.w;
        for x in 0..width {
            let p = image.pixels.pixels[row + rect.x - image.area.x + x * rect.w / width];
            bytes.extend_from_slice(&[p.b(), p.g(), p.r(), 255]);
        }
    }
    Some(json!({"width":width,"height":height,"bgra":STANDARD.encode(bytes)}))
}

#[derive(Default)]
struct Latest {
    sequence: u64,
    feeds: Feeds,
}
struct Capture {
    _worker: Worker<()>,
    latest: Arc<Mutex<Latest>>,
    keys: Vec<source::Key>,
}

impl Capture {
    fn snapshot(&self, request: &Value) -> Option<(u64, Feeds)> {
        let latest = self.latest.lock().unwrap_or_else(|e| e.into_inner());
        (request["sequence"].as_u64() != Some(latest.sequence))
            .then(|| (latest.sequence, latest.feeds.clone()))
    }

    fn start(targets: Targets) -> Result<Self> {
        ensure!(
            !targets.is_empty(),
            "Reconnect an available window before starting feeds."
        );
        let keys = targets.iter().map(|t| t.0).collect();
        let latest = Arc::new(Mutex::new(Latest::default()));
        let out = Arc::clone(&latest);
        let mut worker = Worker::new(move |_, feeds| {
            let mut state = out.lock().unwrap_or_else(|e| e.into_inner());
            state.sequence += 1;
            state.feeds = feeds;
        })?;
        worker.submit((), targets);
        Ok(Self {
            _worker: worker,
            latest,
            keys,
        })
    }
}

fn crop_frame(feed: Option<&Feed>, sequence: u64) -> Result<Value> {
    match feed {
        Some(Feed::Offline(reason)) => bail!("{reason}"),
        Some(Feed::Live(image)) => {
            let frame = pixels(image, Region::FULL, [900, 540])
                .context("The source changed size. Try again.")?;
            Ok(json!({"sequence":sequence,"window":image.window,"frame":frame}))
        }
        _ => Ok(Value::Null),
    }
}

fn cpu_usage(old: [u64; 3], current: [u64; 3], elapsed: Duration) -> Option<u32> {
    if elapsed >= Duration::from_secs(5) {
        return None;
    }
    let total = current[1]
        .checked_sub(old[1])?
        .checked_add(current[2].checked_sub(old[2])?)?;
    let busy = total.checked_sub(current[0].checked_sub(old[0])?)?;
    (total > 0).then(|| (busy as f64 * 100. / total as f64).round() as u32)
}

#[derive(Default)]
pub struct Engine {
    book: Book,
    bytes: Option<Vec<u8>>,
    loaded: bool,
    revision: u64,
    picker: u64,
    sources: Vec<Source>,
    capture: Option<Capture>,
    crop: Option<(Source, Capture)>,
    crop_id: u64,
    cpu: Option<([u64; 3], Instant)>,
}

impl Engine {
    fn current_source(&self, r: &Value) -> Result<&Source> {
        let tiles = &self.book.current().tiles;
        match &tiles[index(r, tiles.len())?].content {
            Content::Window {
                source: Some(s), ..
            } => Ok(s),
            _ => bail!("Reconnect this tile to a window first."),
        }
    }

    fn picked(&self, r: &Value) -> Result<&Source> {
        ensure!(
            r["picker"].as_u64() == Some(self.picker),
            "Refresh the window list."
        );
        let i = serde_json::from_value::<usize>(r["source"].clone())?;
        let chosen = self.sources.get(i).context("Choose a window.")?;
        chosen.check()?;
        Ok(chosen)
    }

    fn summary(&self) -> Value {
        let layout = self.book.current();
        let names: Vec<_> = self.book.layouts.iter().map(|l| &l.name).collect();
        let diagrams: Vec<_> = self.book.layouts.iter().map(Layout::diagram).collect();
        let mut tiles = vec![];
        for (i, t) in layout.tiles.iter().enumerate() {
            let mut v = json!(t);
            v["place"] = json!(layout.placement(i));
            if let Content::Window { source, saved, .. } = &t.content {
                v.as_object_mut().unwrap().remove("saved");
                v["remember"] = json!(saved.is_some());
                if let Some(s) = source {
                    v["connected"] = json!(s.title);
                }
            }
            tiles.push(v);
        }
        json!({"engine":std::process::id(),"revision":self.revision,"layouts":names,"diagrams":diagrams,"active":self.book.active,
            "columns":layout.columns,"snap":layout.snap,"tiles":tiles,"running":self.capture.is_some()})
    }

    fn preview(&mut self, request: &Value) -> Result<Value> {
        ensure!(
            request["id"].as_u64() == Some(self.crop_id),
            "This crop preview is no longer active."
        );
        let (source, capture) = self.crop.take().context("Open a crop preview first.")?;
        source.check()?;
        let result = match capture.snapshot(request) {
            Some((sequence, feeds)) => crop_frame(feeds.get(&source.key), sequence)?,
            None => Value::Null,
        };
        self.crop = Some((source, capture));
        Ok(result)
    }

    fn frames(&self, r: &Value) -> Value {
        let Some(capture) = &self.capture else {
            return Value::Null;
        };
        let Some((sequence, feeds)) = capture.snapshot(r) else {
            return Value::Null;
        };
        let mut rows = vec![];
        for (index, t) in self.book.current().tiles.iter().enumerate() {
            if let Content::Window {
                source: Some(source),
                crop,
                ..
            } = &t.content
            {
                let feed = feeds.get(&source.key);
                let status = if !capture.keys.contains(&source.key) {
                    "Unavailable · reconnect"
                } else {
                    feed.map_or("Connecting…", Feed::label)
                };
                let data = feed
                    .and_then(|f| f.image())
                    .and_then(|im| pixels(im, *crop, [432, 270]));
                rows.push(json!({"index":index,"status":status,"image":data}));
            }
        }
        json!({"sequence":sequence,"frames":rows})
    }

    fn metrics(&mut self) -> Value {
        let mut times = [FILETIME::default(); 3];
        let mut memory = MEMORYSTATUSEX {
            dwLength: size_of::<MEMORYSTATUSEX>() as u32,
            ..Default::default()
        };
        let cpu = if unsafe { GetSystemTimes(&mut times[0], &mut times[1], &mut times[2]) } != 0 {
            let current = times.map(|t| ((t.dwHighDateTime as u64) << 32) | t.dwLowDateTime as u64);
            self.cpu
                .replace((current, Instant::now()))
                .and_then(|(old, at)| cpu_usage(old, current, at.elapsed()))
        } else {
            self.cpu = None;
            None
        };
        let ram =
            (unsafe { GlobalMemoryStatusEx(&mut memory) } != 0).then_some(memory.dwMemoryLoad);
        json!({"cpu":cpu,"ram":ram,"used":memory.ullTotalPhys.saturating_sub(memory.ullAvailPhys),"total":memory.ullTotalPhys})
    }

    pub fn handle(&mut self, r: &Value) -> Result<Value> {
        let op = text(r, "op")?;
        match op {
            "load" => {
                self.crop = None;
                if !self.loaded {
                    let bytes = read(&crate::data_dir()?.join("layouts.json"))?;
                    let mut book: Book = bytes
                        .as_deref()
                        .map(serde_json::from_slice)
                        .transpose()?
                        .unwrap_or_default();
                    book.validate()?;
                    let host = serde_json::from_value(r["host"].clone())?;
                    for tile in book.layouts.iter_mut().flat_map(|l| &mut l.tiles) {
                        if let Content::Window {
                            source,
                            saved: Some(saved),
                            ..
                        } = &mut tile.content
                            && saved.reconnectable(host)
                        {
                            *source = Some(saved.clone());
                        }
                    }
                    self.book = book;
                    self.bytes = bytes;
                    self.loaded = true;
                    self.revision += 1;
                }
                return Ok(self.summary());
            }
            "sources" => {
                self.crop = None;
                self.picker += 1;
                self.sources.clear();
                self.sources = source::list(serde_json::from_value(r["host"].clone())?)?;
                let entries: Vec<_> = self
                    .sources
                    .iter()
                    .enumerate()
                    .map(|(i, s)| json!({"index":i,"app":s.app,"title":s.title}))
                    .collect();
                return Ok(json!({"picker":self.picker,"entries":entries}));
            }
            "pause" => {
                self.capture = None;
                self.crop = None;
                self.cpu = None;
                return Ok(self.summary());
            }
            "stopCrop" => {
                if r["id"].as_u64() == Some(self.crop_id) {
                    self.crop = None;
                }
                return Ok(Value::Null);
            }
            "metrics" => return Ok(self.metrics()),
            _ => {}
        }
        ensure!(
            self.loaded && r["revision"].as_u64() == Some(self.revision),
            "Dashboard changed. Reopen it before continuing."
        );
        if op == "frames" {
            return Ok(self.frames(r));
        }
        if op == "activate" {
            self.current_source(r)?.activate()?;
            return Ok(Value::Null);
        }
        if op == "cropFrame" {
            return self.preview(r);
        }
        if op == "startCrop" {
            self.crop = None;
            ensure!(
                self.capture.is_none(),
                "Pause the dashboard before opening a crop preview."
            );
            let source = if r["source"].is_null() {
                let s = self.current_source(r)?;
                s.check()?;
                s
            } else {
                self.picked(r)?
            };
            let capture = Capture::start(vec![(source.key, Region::FULL)])?;
            self.crop = Some((source.clone(), capture));
            self.crop_id += 1;
            return Ok(json!({"id":self.crop_id}));
        }
        if op == "start" {
            ensure!(self.crop.is_none(), "Close the crop preview first.");
            let mut targets = self.book.targets();
            for tile in &self.book.current().tiles {
                if let Content::Window {
                    source: Some(s), ..
                } = &tile.content
                    && s.check().is_err()
                {
                    targets.retain(|t| t.0 != s.key);
                }
            }
            self.capture = Some(Capture::start(targets)?);
            return Ok(self.summary());
        }
        let mut next = self.book.clone();
        let source = if op == "saveTile" && r["kind"] == "Window" && !r["source"].is_null() {
            Some(self.picked(r)?.clone())
        } else {
            None
        };
        let now = SystemTime::now().duration_since(UNIX_EPOCH)?.as_millis() as u64;
        next.edit(r, source, now)?;
        let data = serde_json::to_vec(&next)?;
        ensure!(data.len() <= LIMIT, "Layouts exceed 4 MiB.");
        let file = crate::data_dir()?.join("layouts.json");
        ensure!(
            read(&file)? == self.bytes,
            "Layouts changed outside Mosaic. Reopen before editing."
        );
        crate::store::save(&file, &data)?;
        if next.active != self.book.active || next.targets() != self.book.targets() {
            self.capture = None;
        }
        self.crop = None;
        self.book = next;
        self.bytes = Some(data);
        self.sources.clear();
        self.revision += 1;
        Ok(self.summary())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use rusty_mosaic_engine::egui::{Color32, ColorImage};

    #[test]
    fn freeform_motion_retains_pixels_and_order_on_edit_until_grid_reset() {
        let mut book = Book::default();
        for name in ["One", "Two", "Three"] {
            book.edit(
                &json!({"op":"saveTile","label":name,"kind":"Clock"}),
                None,
                0,
            )
            .unwrap();
        }
        let initial = book.current().placement(1);
        book.edit(&json!({"op":"snap","snap":true}), None, 0)
            .unwrap();
        book.edit(
            &json!({"op":"drag","index":0,"delta":[0.124,0.09]}),
            None,
            0,
        )
        .unwrap();
        assert_eq!(book.current().placement(1), initial);
        assert_eq!(book.current().placement(0).left, 0.1);
        book.edit(
            &json!({"op":"drag","index":0,"delta":[0.25,5.],"resize":true}),
            None,
            0,
        )
        .unwrap();
        let resized = book.current().placement(0);
        assert_eq!((resized.right, resized.bottom), (0.85, 1.));
        book.edit(&json!({"op":"front","index":0}), None, 0)
            .unwrap();
        book.edit(
            &json!({"op":"saveTile","index":2,"label":"Time","kind":"Clock","date":false}),
            None,
            0,
        )
        .unwrap();
        let mut book: Book = serde_json::from_value(json!(book)).unwrap();
        assert_eq!(book.current().placement(2), resized);
        book.edit(&json!({"op":"grid","columns":1}), None, 0)
            .unwrap();
        book.edit(&json!({"op":"remove","index":0}), None, 0)
            .unwrap();
        assert_eq!(book.current().placement(1), Region::cell(1, 2, 1));
    }

    #[test]
    fn old_grid_and_widgets_load_with_defaults_and_note_options_stay_bounded() {
        let mut book: Book = serde_json::from_value(
            json!({"active":0,"layouts":[{"name":"Desk","columns":0,"tiles":[
                {"label":"Note","kind":"Note","text":"abc"},
                {"label":"CPU","kind":"System"},
                {"label":"Now","kind":"Clock","utc":false,"twelve":true}
            ]}]}),
        )
        .unwrap();
        book.validate().unwrap();
        assert!(matches!(
            book.current().tiles[2].content,
            Content::Clock {
                date: true,
                show_seconds: true,
                ..
            }
        ));
        assert!(
            book.edit(
                &json!({"op":"saveTile","kind":"Note","label":"Bad","text":"abc","size":5}),
                None,
                0
            )
            .is_err()
        );
    }

    #[test]
    fn pause_persists_remaining_time_and_copy_resets() {
        let mut book = Book::default();
        book.edit(
            &json!({"op":"saveTile","label":"Break","kind":"Countdown","seconds":20}),
            None,
            0,
        )
        .unwrap();
        let toggle = json!({"op":"toggle","index":0});
        book.edit(&toggle, None, 10).unwrap();
        book.edit(&toggle, None, 6010).unwrap();
        let mut book: Book = serde_json::from_slice(&serde_json::to_vec(&book).unwrap()).unwrap();
        book.edit(&json!({"op":"duplicate","index":0}), None, 9000)
            .unwrap();
        let tiles = &book.current().tiles;
        assert!(matches!(
            tiles[0].content,
            Content::Countdown {
                remaining: 14000,
                deadline: None,
                ..
            }
        ));
        assert!(matches!(
            tiles[1].content,
            Content::Countdown {
                remaining: 20000,
                deadline: None,
                ..
            }
        ));
    }

    #[test]
    fn frame_transfer_stays_inside_requested_crop() {
        let size = [4, 1];
        let image = Image {
            window: size,
            area: Region::FULL.pixels(size, true).unwrap(),
            pixels: Arc::new(ColorImage::new(
                size,
                vec![Color32::RED, Color32::GREEN, Color32::BLUE, Color32::RED],
            )),
        };
        let crop = Region {
            left: 0.24,
            right: 0.8,
            ..Region::FULL
        };
        let value = pixels(&image, crop, [432, 270]).unwrap();
        assert_eq!(
            STANDARD.decode(value["bgra"].as_str().unwrap()).unwrap(),
            [0, 255, 0, 255, 255, 0, 0, 255]
        );
    }

    #[test]
    fn preview_requires_an_explicit_source_and_exposes_only_complete_frames() {
        let mut engine = Engine {
            loaded: true,
            ..Default::default()
        };
        for request in [
            json!({"op":"startCrop","revision":0,"index":0}),
            json!({"op":"startCrop","revision":0,"source":0,"picker":1}),
            json!({"op":"cropFrame","revision":0,"id":0}),
        ] {
            assert!(engine.handle(&request).is_err());
            assert!(engine.crop.is_none());
        }
        assert!(crop_frame(Some(&Feed::Connecting), 0).unwrap().is_null());
        assert!(crop_frame(Some(&Feed::Offline("Private".into())), 1).is_err());
        let size = [4, 2];
        let mut image = Image {
            window: size,
            area: Region::FULL.pixels(size, true).unwrap(),
            pixels: Arc::new(ColorImage::new(size, vec![Color32::BLUE; 8])),
        };
        let frame = crop_frame(Some(&Feed::Live(image.clone())), 3).unwrap();
        assert_eq!(frame["sequence"], 3);
        assert_eq!(frame["window"], json!(size));
        assert_eq!(frame["frame"]["height"], 2);
        image.area.w = 2;
        assert!(crop_frame(Some(&Feed::Live(image)), 4).is_err());
    }

    #[test]
    fn cpu_skips_stale_or_invalid_counter_intervals() {
        let old = [100, 250, 30];
        let now = [125, 290, 40];
        let interval = Duration::from_secs(1);
        assert_eq!(cpu_usage(old, now, interval), Some(50));
        assert_eq!(cpu_usage(old, old, interval), None);
        assert_eq!(cpu_usage(now, old, interval), None);
        assert_eq!(cpu_usage(old, now, Duration::from_secs(6)), None);
    }

    #[test]
    fn inactive_layout_copy_and_rename_preserve_the_original_and_its_geometry() {
        let mut book = Book::default();
        book.edit(
            &json!({"op":"saveTile","kind":"Note","label":"Memo","text":"Ready"}),
            None,
            0,
        )
        .unwrap();
        book.edit(
            &json!({"op":"drag","index":0,"delta":[-0.25,-0.2],"resize":true}),
            None,
            0,
        )
        .unwrap();
        let diagram = book.current().diagram();
        assert_eq!(diagram["rects"][0]["right"], 0.75);
        assert!(!diagram.to_string().contains("Ready"));
        for request in [
            json!({"op":"new","name":"Desk"}),
            json!({"op":"rename","index":0,"name":"Notes"}),
        ] {
            book.edit(&request, None, 0).unwrap();
            assert_eq!(book.current().name, "Desk");
        }
        assert!(
            book.edit(&json!({"op":"rename","index":0,"name":"desk"}), None, 0)
                .is_err()
        );
        book.edit(&json!({"op":"copyLayout","index":0,"name":"Copy"}), None, 0)
            .unwrap();
        assert_eq!(book.current().diagram(), diagram);
        assert_eq!(book.current().name, "Copy");
        assert_eq!(book.layouts[0].name, "Notes");
    }

    #[test]
    fn deleting_an_earlier_layout_keeps_current_dashboard_selected() {
        let mut book = Book::default();
        for name in ["Work", "Break"] {
            book.edit(&json!({"op":"new","name":name}), None, 0)
                .unwrap();
        }
        book.edit(&json!({"op":"open","index":1}), None, 0).unwrap();
        book.edit(&json!({"op":"deleteLayout","index":0}), None, 0)
            .unwrap();
        assert_eq!(book.current().name, "Work");
    }
}
