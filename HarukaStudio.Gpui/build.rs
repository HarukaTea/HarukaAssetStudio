use std::fs;

fn main() {
    const PROPS: &str = "../Directory.Build.props";
    println!("cargo:rerun-if-changed={PROPS}");
    println!("cargo:rerun-if-changed=studio.rc");
    println!("cargo:rerun-if-changed=../HarukaStudio.Desktop/Resources/as.ico");
    let props = fs::read_to_string(PROPS).expect("read Directory.Build.props");
    let value = |tag: &str| {
        props
            .split_once(&format!("<{tag}>"))
            .and_then(|(_, v)| v.split_once(&format!("</{tag}>")))
            .expect("desktop version in Directory.Build.props")
            .0
            .trim()
    };
    let version = value("Version");
    let file = value("FileVersion");
    println!("cargo:rustc-env=HARUKA_VERSION={version}");
    embed_resource::compile(
        "studio.rc",
        &[
            format!("STUDIO_VERSION=\"{version}\""),
            format!("FILE_VERSION_TEXT=\"{file}\""),
            format!("FILE_VERSION_NUMBER={}", file.replace('.', ",")),
        ],
    )
    .manifest_required()
    .expect("compile Windows icon and version metadata");
}
