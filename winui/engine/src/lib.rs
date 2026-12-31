//! Share the existing decoder, safe publisher and worker queue, without a GUI dependency.
include!(r"..\..\..\src\lib.rs");

#[path = r"..\..\..\src\queue.rs"]
pub mod queue;

pub mod engine {
    pub use crate::{Export, Plan, Preview, Progress};
    use crate::{Result, check_folder, check_image, ensure};
    use image::{ImageFormat, ImageReader};
    use std::{fs::File, io::BufReader, os::windows::fs::OpenOptionsExt, path::Path};
    use windows_sys::Win32::Storage::FileSystem::FILE_SHARE_READ;

    fn checked_source(path: &Path) -> Result<File> {
        check_image(path)?;
        let file = File::options()
            .read(true)
            .share_mode(FILE_SHARE_READ)
            .open(path)?;
        let format = if path
            .extension()
            .is_some_and(|ext| ext.eq_ignore_ascii_case("jfif"))
        {
            ImageFormat::Jpeg
        } else {
            ImageFormat::from_path(path)?
        };
        let source = ImageReader::new(BufReader::new(&file)).with_guessed_format()?;
        ensure!(
            source.format() == Some(format),
            "The file contents do not match the image extension."
        );
        Ok(file)
    }

    pub fn convert(path: &Path, plan: &Plan, progress: &Progress) -> Result<Export> {
        // The selection or output folder may have changed since preview.
        let _reader = checked_source(path)?;
        if let Some(folder) = &plan.folder {
            check_folder(folder)?;
        }
        crate::convert(path, plan, progress)
    }

    pub fn inspect(path: &Path, progress: &Progress) -> Result<Preview> {
        let _reader = checked_source(path)?;
        crate::inspect(path, progress)
    }
}

fn check_local(path: &Path) -> Result<()> {
    use std::os::windows::fs::MetadataExt;
    use windows_sys::Win32::Storage::FileSystem::{
        FILE_ATTRIBUTE_OFFLINE, FILE_ATTRIBUTE_REPARSE_POINT,
    };

    local(path)?;
    ensure!(
        !path.components().any(|part| part == Component::ParentDir),
        "Choose a full path on a local drive."
    );
    for ancestor in path.ancestors().collect::<Vec<_>>().into_iter().rev() {
        let flags = ancestor.symlink_metadata()?.file_attributes();
        ensure!(
            flags & (FILE_ATTRIBUTE_OFFLINE | FILE_ATTRIBUTE_REPARSE_POINT) == 0,
            "Choose a local file or folder, not a link or online-only placeholder."
        );
    }
    Ok(())
}

pub fn check_image(path: &Path) -> Result<()> {
    check_local(path)?;
    ensure!(
        path.symlink_metadata()?.is_file(),
        "Choose individual images, not folders or links."
    );
    ensure!(
        input_size(path)? <= 256 << 20,
        "Choose images up to 256 MiB."
    );
    Ok(())
}

pub fn check_folder(path: &Path) -> Result<()> {
    check_local(path)?;
    ensure!(
        path.symlink_metadata()?.is_dir(),
        "Choose an existing output folder on a local drive."
    );
    Ok(())
}

// The classic inspector calls just a byte formatter and a pixel-buffer constructor.
// Adapt those two names to a plain RGBA buffer for the native image control.
extern crate self as pulse_ui;
pub mod egui {
    pub use crate::Thumbnail as ColorImage;
}

pub fn bytes(size: u64) -> String {
    if size < 1 << 20 {
        format!("{:.1} KiB", size as f64 / 1024.)
    } else {
        format!("{:.2} MiB", size as f64 / 1048576.)
    }
}

pub struct Thumbnail {
    pub width: usize,
    pub height: usize,
    pub rgba: Vec<Sample>,
}

pub struct Sample(pub [u8; 4]);

impl Thumbnail {
    pub fn from_rgba_unmultiplied([width, height]: [usize; 2], data: &[u8]) -> Self {
        let rgba = data
            .as_chunks::<4>()
            .0
            .iter()
            .copied()
            .map(Sample)
            .collect();
        Self {
            width,
            height,
            rgba,
        }
    }
}

#[cfg(test)]
impl std::ops::Index<(usize, usize)> for Thumbnail {
    type Output = Sample;

    fn index(&self, (x, y): (usize, usize)) -> &Sample {
        &self.rgba[y * self.width + x]
    }
}

#[cfg(test)]
impl Sample {
    pub fn r(&self) -> u8 {
        self.0[0]
    }
}
