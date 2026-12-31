use anyhow::{Context, Result, ensure};
use base64::{Engine as _, engine::general_purpose::STANDARD};
use image::{ImageEncoder, codecs::png::PngEncoder};
use rusty_imageconverter_engine::{
    Export, Format, MAX_SIDE, Plan, Preview, Progress, Settings, Size, Thumbnail, check_folder,
    check_image,
    engine::inspect,
    queue::{LIMIT, Queue, State},
};
use serde::Deserialize;
use serde_json::{Value, json};
use std::{collections::VecDeque, path::PathBuf};

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Options {
    format: usize,
    size: usize,
    width: u32,
    height: u32,
    quality: u8,
    compress_png: bool,
    keep_alpha: bool,
    black: bool,
}

impl Options {
    fn settings(self) -> Result<Settings> {
        let formats = [
            Format::Png,
            Format::Jpeg,
            Format::WebP,
            Format::Bmp,
            Format::Tiff,
        ];
        let sizes = [Size::Original, Size::Edge, Size::Box];
        let format = *formats
            .get(self.format)
            .context("Choose an output format.")?;
        let size = *sizes.get(self.size).context("Choose a resize mode.")?;
        ensure!(
            size == Size::Original || (1..=MAX_SIDE).contains(&self.width),
            "Width must be 1 to 16,384 pixels."
        );
        ensure!(
            size != Size::Box || (1..=MAX_SIDE).contains(&self.height),
            "Height must be 1 to 16,384 pixels."
        );
        ensure!(
            (1..=100).contains(&self.quality),
            "JPEG quality must be 1–100."
        );
        Ok(Settings {
            format,
            size,
            width: self.width,
            height: self.height,
            quality: self.quality,
            compress_png: self.compress_png,
            keep_alpha: self.keep_alpha,
            black: self.black,
        })
    }
}

#[derive(Deserialize)]
#[serde(tag = "op", rename_all = "snake_case")]
enum Request {
    Add {
        paths: Vec<PathBuf>,
    },
    Select {
        index: usize,
    },
    Configure {
        options: Options,
    },
    Destination {
        path: PathBuf,
    },
    Remove,
    Clear,
    Start {
        options: Options,
        folder: Option<PathBuf>,
    },
    Poll,
    Cancel,
    History,
    ClearHistory,
    Output {
        index: usize,
    },
}

fn render(pixels: &Thumbnail, matte: Option<u8>) -> Result<String> {
    let mut rgb = Vec::with_capacity(pixels.rgba.len() * 3);
    for (index, sample) in pixels.rgba.iter().enumerate() {
        let x = index % pixels.width;
        let y = index / pixels.width;
        let checker = if (x / 10 + y / 10).is_multiple_of(2) {
            234
        } else {
            197
        };
        let background = u16::from(matte.unwrap_or(checker));
        let [r, g, b, a] = sample.0;
        let a = u16::from(a);
        for channel in [r, g, b] {
            rgb.push(((u16::from(channel) * a + background * (255 - a) + 127) / 255) as u8);
        }
    }
    let mut bytes = Vec::new();
    PngEncoder::new(&mut bytes).write_image(
        &rgb,
        pixels.width as u32,
        pixels.height as u32,
        image::ExtendedColorType::Rgb8,
    )?;
    Ok(STANDARD.encode(bytes))
}

fn preview(photo: &Preview, settings: &Settings) -> Result<Value> {
    let thumbnail = photo.pixels.as_ref().context("Preview unavailable.")?;
    Ok(json!({
        "image": render(thumbnail, settings.matte())?,
        "summary": photo.summary, "details": photo.details, "target": photo.target(settings)
    }))
}

fn output(item: &Export) -> Value {
    json!({"path":item.path,"bytes":item.bytes,"details":item.details})
}

#[derive(Default)]
struct Import {
    pending: VecDeque<PathBuf>,
    validated: Vec<(PathBuf, Preview)>,
    duplicates: usize,
}

#[derive(Default)]
pub struct Engine {
    queue: Queue,
    settings: Settings,
    import: Option<Import>,
}

impl Engine {
    fn begin_import(&mut self, paths: Vec<PathBuf>) -> Result<Value> {
        ensure!(
            (1..=LIMIT).contains(&paths.len()),
            "Choose 1–128 local images."
        );
        let mut import = Import::default();
        for path in paths {
            check_image(&path).with_context(|| format!("Cannot add {}", path.display()))?;
            let duplicate =
                |other: &PathBuf| other.as_os_str().eq_ignore_ascii_case(path.as_os_str());
            if self.queue.items.iter().any(|item| duplicate(&item.path))
                || import.pending.iter().any(duplicate)
            {
                import.duplicates += 1;
            } else {
                import.pending.push_back(path);
            }
        }
        ensure!(
            self.queue.items.len() + import.pending.len() <= LIMIT,
            "Adding these images would exceed 128 rows. Remove some items first."
        );
        self.validate_next(import)
    }

    fn validate_next(&mut self, mut import: Import) -> Result<Value> {
        // Keep previews provisional until every source has passed the actual still-image decoder.
        if let Some(path) = import.pending.pop_front() {
            let preview = inspect(&path, &Progress::default())
                .with_context(|| format!("Cannot import {}. Queue unchanged", path.display()))?;
            import.validated.push((path, preview));
        }
        if !import.pending.is_empty() {
            let done = import.validated.len();
            let total = done + import.pending.len();
            self.import = Some(import);
            return Ok(
                json!({"busy":true,"stage":format!("Checked {done} of {total} images…"),
                "fraction":done as f64/total as f64}),
            );
        }
        let start = self.queue.items.len();
        self.queue
            .add(import.validated.iter().map(|(p, _)| p.clone()).collect());
        for (item, (_, preview)) in self.queue.items[start..].iter_mut().zip(import.validated) {
            item.preview = Some(preview);
        }
        self.snapshot(import.duplicates)
    }

    fn snapshot(&mut self, skipped: usize) -> Result<Value> {
        let mut selected = Value::Null;
        let mut message = String::new();
        if !self.queue.busy()
            && let Some(entry) = self.queue.items.get_mut(self.queue.selected)
        {
            if entry.preview.is_none() {
                match inspect(&entry.path, &Progress::default()) {
                    Ok(photo) => entry.preview = Some(photo),
                    Err(error) => {
                        message = format!("{error:#}");
                        if matches!(entry.state, State::Ready) {
                            entry.state = State::Failed(message.clone());
                        }
                    }
                }
            }
            if let Some(photo) = &entry.preview {
                selected = preview(photo, &self.settings)?;
            }
        }
        let mut failed = 0;
        let rows: Vec<_> = self.queue.items.iter().map(|entry| {
            let (status, details) = match &entry.state {
                State::Ready => ("Ready", String::new()),
                State::Queued => ("Queued", String::new()),
                State::Converting => ("Converting", String::new()),
                State::Saved(item) => ("Saved", format!("{} · {}", item.details, item.path.display())),
                State::Canceled => ("Canceled", String::new()),
                State::Failed(details) => {
                    failed += 1;
                    ("Failed", details.clone())
                }
            };
            let status = if matches!(entry.state, State::Converting) {
                let (stage, percent) = self.queue.step(entry.id).unwrap_or_default();
                format!("{stage} {percent}%")
            } else {status.into()};
            let saved = match &entry.state {
                State::Saved(item) => Some(output(item)),
                _ => None
            };
            json!({ "name": entry.name(), "path": entry.path, "status":status, "details":details,
                "summary":entry.preview.as_ref().map(|p| &p.summary), "saved":saved })
        }).collect();
        let (stage, fraction) = self.queue.progress().unwrap_or_default();
        Ok(json!({
            "rows": rows, "selected": self.queue.selected, "preview":selected, "message":message,
            "busy": self.queue.busy(), "stage":stage, "fraction":fraction, "skipped":skipped,
            "outstanding":self.queue.outstanding(), "failed":failed, "extension":self.settings.extension()
        }))
    }

    pub fn handle(&mut self, request: &Value) -> Result<Value> {
        use Request::*;
        let request = serde_json::from_value(request.clone())?;
        ensure!(
            (!self.queue.busy() && self.import.is_none()) || matches!(request, Poll | Cancel),
            "Cancel or finish the current batch first."
        );
        if let Some(import) = self.import.take() {
            if matches!(request, Cancel) {
                let mut state = self.snapshot(0)?;
                state["importCanceled"] = json!(true);
                return Ok(state);
            }
            return self.validate_next(import);
        }
        match request {
            Add { paths } => return self.begin_import(paths),
            Select { index } => {
                ensure!(index < self.queue.items.len(), "Choose a queue row.");
                self.queue.selected = index;
            }
            Configure { options } => self.settings = options.settings()?,
            Destination { path } => {
                check_folder(&path)?;
                return Ok(json!(true));
            }
            Remove => self.queue.remove(),
            Clear => self.queue.clear(),
            Start { options, folder } => {
                ensure!(!self.queue.items.is_empty(), "Add image files first.");
                if let Some(path) = &folder {
                    check_folder(path)?;
                }
                self.settings = options.settings()?;
                self.queue.start(&Plan {
                    settings: self.settings,
                    folder,
                });
            }
            Poll => {}
            Cancel => self.queue.cancel(),
            ClearHistory => {
                self.queue.history.clear();
                return Ok(json!([]));
            }
            History => {
                return Ok(Value::Array(
                    self.queue.history.iter().map(output).collect(),
                ));
            }
            Output { index } => {
                let item = self
                    .queue
                    .history
                    .get(index)
                    .context("Select a converted file.")?;
                let photo = inspect(&item.path, &Progress::default())?;
                return preview(&photo, &Settings::default());
            }
        }
        if self.queue.busy() {
            self.queue.tick(false);
        }
        self.snapshot(0)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use image::{Rgba, RgbaImage};
    use std::{
        fs,
        time::{Duration, Instant},
    };

    fn options() -> Value {
        json!({"format":1,"size":2,"width":80,"height":20,"quality":90,
            "compressPng":false,"keepAlpha":true,"black":false})
    }

    #[test]
    fn selection_preview_tracks_matte_and_does_not_write() -> Result<()> {
        let dir = tempfile::tempdir_in(std::path::absolute("src")?)?;
        let path = dir.path().join("alpha.png");
        RgbaImage::from_pixel(120, 60, Rgba([22, 53, 219, 0])).save(&path)?;
        let mut engine = Engine::default();
        let data = engine.handle(&json!({"op":"add","paths":[path, path]}))?;
        assert_eq!(data["skipped"], 1);
        let change = json!({"op":"configure","options":options()});
        let data = engine.handle(&change)?;
        assert_eq!(data["preview"]["target"], "JPEG · 40 × 20 px · white");
        let bytes = STANDARD.decode(data["preview"]["image"].as_str().unwrap())?;
        assert_eq!(
            image::load_from_memory(&bytes)?.into_rgb8()[(0, 0)].0,
            [255; 3]
        );
        assert_eq!(fs::read_dir(dir.path())?.count(), 1);
        Ok(())
    }

    #[test]
    fn invalid_and_canceled_import_never_changes_existing_selection() -> Result<()> {
        let dir = tempfile::tempdir_in(std::path::absolute("src")?)?;
        let old = dir.path().join("previous.png");
        let new = dir.path().join("next.png");
        let bad = dir.path().join("invalid.png");
        RgbaImage::new(20, 12).save(&old)?;
        fs::copy(&old, &new)?;
        fs::write(&bad, b"not an image")?;
        let mut engine = Engine::default();
        engine.handle(&json!({"op":"add","paths":[old]}))?;
        let more = json!({"op":"add","paths":[new,bad]});
        assert_eq!(engine.handle(&more)?["busy"], true);
        let canceled = engine.handle(&json!({"op":"cancel"}))?;
        assert_eq!(canceled["importCanceled"], true);
        assert_eq!(canceled["rows"][0]["path"], json!(old));
        engine.handle(&more)?;
        assert!(engine.handle(&json!({"op":"poll"})).is_err());
        assert_eq!(engine.queue.items.len(), 1);
        assert_eq!(engine.queue.current().unwrap().path, old);
        assert!(
            engine
                .handle(&json!({"op":"add","paths":[dir.path()]}))
                .is_err()
        );
        Ok(())
    }

    #[test]
    fn supported_aliases_import_but_mismatched_content_and_changed_sources_fail() -> Result<()> {
        let dir = tempfile::tempdir_in(std::path::absolute("src")?)?;
        let jpeg = dir.path().join("still.jfif");
        let fake = dir.path().join("not-a-png.png");
        image::RgbImage::new(12, 8).save_with_format(&jpeg, image::ImageFormat::Jpeg)?;
        fs::copy(&jpeg, &fake)?;
        let mut engine = Engine::default();
        engine.handle(&json!({"op":"add","paths":[jpeg]}))?;
        assert!(engine.handle(&json!({"op":"add","paths":[fake]})).is_err());
        RgbaImage::new(12, 8).save_with_format(&jpeg, image::ImageFormat::Png)?;
        assert!(
            rusty_imageconverter_engine::engine::convert(
                &jpeg,
                &Plan::default(),
                &Progress::default()
            )
            .is_err()
        );
        assert_eq!(fs::read_dir(dir.path())?.count(), 2);
        Ok(())
    }

    #[test]
    fn conversion_history_survives_clearing_and_keeps_existing_destination() -> Result<()> {
        let dir = tempfile::tempdir_in(std::path::absolute("src")?)?;
        let path = dir.path().join("frame.png");
        RgbaImage::new(120, 60).save(&path)?;
        let occupied = dir.path().join("frame - converted.jpg");
        fs::write(&occupied, b"existing")?;
        let mut engine = Engine::default();
        engine.handle(&json!({"op":"add","paths":[path]}))?;
        let mut result =
            engine.handle(&json!({"op":"start","options":options(),"folder":dir.path()}))?;
        let start = Instant::now();
        while result["busy"] == true {
            ensure!(
                start.elapsed() < Duration::from_secs(20),
                "Conversion timed out"
            );
            std::thread::sleep(Duration::from_millis(5));
            result = engine.handle(&json!({"op":"poll"}))?;
        }
        assert_eq!(result["outstanding"], 0);
        engine.handle(&json!({"op":"clear"}))?;
        let outputs = engine.handle(&json!({"op":"history"}))?;
        assert_eq!(
            image::image_dimensions(outputs[0]["path"].as_str().unwrap())?,
            (40, 20)
        );
        assert_eq!(fs::read(&occupied)?, b"existing");
        engine.handle(&json!({"op":"clear_history"}))?;
        assert!(engine.queue.history.is_empty());
        assert!(std::path::Path::new(outputs[0]["path"].as_str().unwrap()).is_file());
        Ok(())
    }
}
