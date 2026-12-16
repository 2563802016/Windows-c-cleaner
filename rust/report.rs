//! Stream bounded batches of UI fields. File ownership stays entirely native.
use std::{
    fs::{File, OpenOptions},
    io::{self, BufWriter, Write},
    path::Path,
};
const BOM: &[u8] = b"\xef\xbb\xbf";
const HEADER: &str = "项目名称,分类,处理建议,大小,字节,状态,路径,说明\r\n";
type Next = extern "system" fn(*mut u16, i32) -> i32;

fn csv(out: &mut impl Write, fields: &str) -> io::Result<()> {
    let mut col = 0;
    for field in fields.split_terminator('\0') {
        if col != 0 {
            out.write_all(b",")?;
        }
        let quoted = field.contains(['\r', '\n', '"', ',']);
        if quoted {
            out.write_all(b"\"")?;
        }
        if field.starts_with(['\t', '\r', '\n'])
            || field.trim_start().starts_with(['=', '+', '-', '@'])
        {
            out.write_all(b"'")?;
        }
        if quoted {
            out.write_all(field.replace('"', "\"\"").as_bytes())?;
            out.write_all(b"\"")?;
        } else {
            out.write_all(field.as_bytes())?;
        }
        col = (col + 1) % 8;
        if col == 0 {
            out.write_all(b"\r\n")?;
        }
    }
    if col != 0 {
        return Err(io::ErrorKind::InvalidData.into());
    }
    Ok(())
}
fn write(path: &Path, log: bool, next: Next) -> io::Result<()> {
    let file = if log {
        OpenOptions::new().append(true).create(true).open(path)?
    } else {
        File::create(path)?
    };
    let mut out = BufWriter::new(file);
    if out.get_ref().metadata()?.len() == 0 {
        out.write_all(BOM)?;
    }
    if !log {
        out.write_all(HEADER.as_bytes())?;
    }
    let mut buf = vec![0u16; if log { 1024 } else { 65536 }];
    loop {
        let n = next(buf.as_mut_ptr(), buf.len() as i32);
        if n < 0 || n > 16 * 1024 * 1024 {
            return Err(io::ErrorKind::InvalidData.into());
        }
        if n == 0 {
            break;
        }
        if n as usize > buf.len() {
            buf.resize(n as usize, 0);
            continue;
        }
        let data = String::from_utf16_lossy(&buf[..n as usize]);
        if log {
            out.write_all(data.as_bytes())?;
            out.write_all(b"\r\n")?;
        } else {
            csv(&mut out, &data)?;
        }
    }
    out.flush()
}
#[unsafe(no_mangle)]
unsafe extern "system" fn cc_report(path: *const u16, len: usize, log: i32, next: Next) -> i32 {
    std::panic::catch_unwind(|| {
        let path = String::from_utf16_lossy(unsafe { std::slice::from_raw_parts(path, len) });
        match write(Path::new(&path), log != 0, next) {
            Ok(()) => 0,
            Err(e) => e.raw_os_error().unwrap_or(13),
        }
    })
    .unwrap_or(13)
}
#[cfg(test)]
mod tests {
    #[test]
    fn csv_quotes_and_formulas() {
        let mut bytes = vec![];
        super::csv(&mut bytes, "=x\0  +x\0@x\0a,b\0\"x\"\0a\nb\0中文\0\0").unwrap();
        assert_eq!(
            String::from_utf8(bytes).unwrap(),
            "'=x,'  +x,'@x,\"a,b\",\"\"\"x\"\"\",\"a\nb\",中文,\r\n"
        );
    }
}
