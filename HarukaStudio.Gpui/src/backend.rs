use async_channel::Receiver;
use serde_json::{Value, json};
use std::{
    env,
    io::{self, BufRead, BufReader, Read, Write},
    path::PathBuf,
    process::{Command, Stdio},
    sync::mpsc::{Sender, channel},
    thread,
};

pub struct Packet {
    pub view: String,
    pub payload: Value,
    pub bytes: Vec<u8>,
}

fn read_frame(reader: &mut impl BufRead) -> io::Result<Option<Packet>> {
    let mut line = String::new();
    if reader.read_line(&mut line)? == 0 {
        return Ok(None);
    }
    let mut header: Value = serde_json::from_str(&line)?;
    let length = header["length"]
        .as_u64()
        .and_then(|n| usize::try_from(n).ok())
        .ok_or_else(|| io::Error::other("资源消息长度无效"))?;
    let mut bytes = Vec::new();
    reader.take(length as u64).read_to_end(&mut bytes)?;
    if bytes.len() != length {
        return Err(io::Error::new(
            io::ErrorKind::UnexpectedEof,
            "资源数据传输中断",
        ));
    }
    Ok(Some(Packet {
        view: header["view"].as_str().unwrap_or_default().into(),
        payload: header["payload"].take(),
        bytes,
    }))
}

pub fn executable() -> io::Result<PathBuf> {
    if let Some(path) = env::var_os("HARUKA_STUDIO_BACKEND") {
        return std::fs::canonicalize(path);
    }
    let primary = env::current_exe()?;
    let packaged = primary
        .with_file_name("bin")
        .join("HarukaStudio.Desktop.exe");
    Ok(if packaged.is_file() {
        packaged
    } else {
        primary.with_file_name("HarukaStudio.Desktop.exe")
    })
}

pub fn connect(owner: isize) -> io::Result<(Sender<Value>, Receiver<Packet>)> {
    let mut child = Command::new(executable()?)
        .arg("--gpui")
        .env("HARUKA_WINDOW_OWNER", owner.to_string())
        .args(env::args_os().skip(1))
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .spawn()?;
    let mut input = child.stdin.take().unwrap();
    let mut output = BufReader::new(child.stdout.take().unwrap());
    let (send, commands) = channel::<Value>();
    let (events, receive) = async_channel::bounded(16);
    thread::spawn(move || {
        for command in commands {
            if serde_json::to_writer(&mut input, &command).is_err()
                || input.write_all(b"\n").and_then(|_| input.flush()).is_err()
            {
                break;
            }
        }
    });
    thread::spawn(move || {
        let result = loop {
            match read_frame(&mut output) {
                Ok(Some(packet)) => {
                    if events.send_blocking(packet).is_err() {
                        break Ok(());
                    }
                }
                Ok(None) => break Ok(()),
                Err(error) => break Err(error),
            }
        };
        drop(output);
        if result.is_err() {
            let _ = child.kill();
        }
        let status = child.wait();
        let message = match (result, status) {
            (Err(error), _) | (_, Err(error)) => error.to_string(),
            (_, Ok(status)) => format!("资源后端已退出（{status}）"),
        };
        let _ = events.send_blocking(Packet {
            view: String::new(),
            payload: json!({"type":"disconnected","text":message}),
            bytes: Vec::new(),
        });
    });
    Ok((send, receive))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn binary_preview_and_following_event_keep_their_boundaries() {
        let mut stream = &b"{\"view\":\"preview\",\"payload\":{},\"length\":3}\n\x00\n\xff{\"view\":\"assets\",\"payload\":{},\"length\":0}\n"[..];
        assert_eq!(
            read_frame(&mut stream).unwrap().unwrap().bytes,
            [0, 10, 255]
        );
        assert_eq!(read_frame(&mut stream).unwrap().unwrap().view, "assets");
        assert!(read_frame(&mut stream).unwrap().is_none());
        let mut truncated = &b"{\"view\":\"preview\",\"payload\":{},\"length\":4}\nabc"[..];
        assert!(
            matches!(read_frame(&mut truncated), Err(e) if e.kind()==io::ErrorKind::UnexpectedEof)
        );
    }
}
