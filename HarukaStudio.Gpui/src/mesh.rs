use gpui::{prelude::*, *};
use image::{Frame, RgbaImage};
use std::{
    io,
    sync::{Arc, mpsc},
    thread,
};
use windows::{
    Win32::Graphics::{Direct3D::Fxc::D3DCompile, Direct3D::*, Direct3D11::*, Dxgi::Common::*},
    core::{PCSTR, s},
};

type Result<T> = std::result::Result<T, Box<dyn std::error::Error>>;
const SHADER: &[u8] = include_bytes!("mesh.hlsl");

#[derive(Clone, Copy)]
struct Camera {
    yaw: f32,
    pitch: f32,
    zoom: f32,
    x: f32,
    y: f32,
    wire: u8,
    flat: bool,
    shade: bool,
    width: u32,
    height: u32,
}
impl Default for Camera {
    fn default() -> Self {
        Self {
            yaw: -0.65,
            pitch: -0.35,
            zoom: 0.8,
            x: 0.,
            y: 0.,
            wire: 0,
            flat: false,
            shade: true,
            width: 640,
            height: 480,
        }
    }
}

struct Renderer {
    device: ID3D11Device,
    ctx: ID3D11DeviceContext,
    constants: ID3D11Buffer,
    solid: ID3D11RasterizerState,
    wire: ID3D11RasterizerState,
    count: u32,
    target: Option<Target>,
}
struct Target {
    size: (u32, u32),
    color: ID3D11Texture2D,
    staging: ID3D11Texture2D,
    view: ID3D11RenderTargetView,
    depth: ID3D11DepthStencilView,
}

fn compile(entry: PCSTR, target: PCSTR) -> Result<Vec<u8>> {
    let mut code = None;
    unsafe {
        D3DCompile(
            SHADER.as_ptr().cast(),
            SHADER.len(),
            None,
            None,
            None,
            entry,
            target,
            0,
            0,
            &mut code,
            None,
        )?;
        let code = code.unwrap();
        Ok(
            std::slice::from_raw_parts(code.GetBufferPointer().cast(), code.GetBufferSize())
                .to_vec(),
        )
    }
}

fn buffer<T>(device: &ID3D11Device, data: &[T], bind: D3D11_BIND_FLAG) -> Result<ID3D11Buffer> {
    let length = u32::try_from(std::mem::size_of_val(data))?;
    let desc = D3D11_BUFFER_DESC {
        ByteWidth: length,
        BindFlags: bind.0 as u32,
        ..Default::default()
    };
    let initial = D3D11_SUBRESOURCE_DATA {
        pSysMem: data.as_ptr().cast(),
        ..Default::default()
    };
    let mut buf = None;
    unsafe {
        device.CreateBuffer(&desc, Some(&initial), Some(&mut buf))?;
    }
    Ok(buf.unwrap())
}

fn texture(device: &ID3D11Device, desc: D3D11_TEXTURE2D_DESC) -> Result<ID3D11Texture2D> {
    let mut texture = None;
    unsafe {
        device.CreateTexture2D(&desc, None, Some(&mut texture))?;
    }
    Ok(texture.unwrap())
}

impl Target {
    fn new(device: &ID3D11Device, width: u32, height: u32) -> Result<Self> {
        let desc = D3D11_TEXTURE2D_DESC {
            Width: width,
            Height: height,
            MipLevels: 1,
            ArraySize: 1,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            Format: DXGI_FORMAT_B8G8R8A8_UNORM,
            BindFlags: D3D11_BIND_RENDER_TARGET.0 as u32,
            ..Default::default()
        };
        let color = texture(device, desc)?;
        let staging = texture(
            device,
            D3D11_TEXTURE2D_DESC {
                Usage: D3D11_USAGE_STAGING,
                CPUAccessFlags: D3D11_CPU_ACCESS_READ.0 as u32,
                BindFlags: 0,
                ..desc
            },
        )?;
        let depth_texture = texture(
            device,
            D3D11_TEXTURE2D_DESC {
                Format: DXGI_FORMAT_D32_FLOAT,
                BindFlags: D3D11_BIND_DEPTH_STENCIL.0 as u32,
                ..desc
            },
        )?;
        let (mut view, mut depth) = (None, None);
        unsafe {
            device.CreateRenderTargetView(&color, None, Some(&mut view))?;
            device.CreateDepthStencilView(&depth_texture, None, Some(&mut depth))?;
        }
        Ok(Self {
            size: (width, height),
            color,
            staging,
            view: view.unwrap(),
            depth: depth.unwrap(),
        })
    }
}

impl Renderer {
    fn new(bytes: &[u8]) -> Result<Self> {
        let invalid = || io::Error::other("无效的模型预览数据");
        let word =
            |offset: usize| u32::from_le_bytes(bytes[offset..offset + 4].try_into().unwrap());
        if bytes.len() < 16 {
            return Err(invalid().into());
        }
        let (vertices, count, normals, colors) = (
            word(0) as usize,
            word(4),
            word(8) as usize,
            word(12) as usize,
        );
        if vertices == 0
            || count < 3
            || normals > 1
            || colors > 1
            || bytes.len() != 16 + vertices * 12 * (1 + normals + colors) + count as usize * 4
        {
            return Err(invalid().into());
        }
        let mut data = Vec::with_capacity(vertices);
        let (mut min, mut max) = ([f32::INFINITY; 3], [f32::NEG_INFINITY; 3]);
        for i in 0..vertices {
            let mut v = [0.; 9];
            for j in 0..3 {
                let at = 16 + 12 * i + 4 * j;
                v[j] = f32::from_bits(word(at));
                if v[j].is_finite() {
                    min[j] = min[j].min(v[j]);
                    max[j] = max[j].max(v[j]);
                }
                if normals != 0 {
                    v[j + 3] = f32::from_bits(word(at + vertices * 12));
                }
                v[j + 6] = if colors != 0 {
                    f32::from_bits(word(at + vertices * 12 * (1 + normals)))
                } else {
                    0.69
                };
            }
            data.push(v);
        }
        let extent = (0..3)
            .map(|j| (max[j] - min[j]).powi(2))
            .sum::<f32>()
            .sqrt();
        if !extent.is_finite() {
            return Err(invalid().into());
        }
        for vertex in &mut data {
            for j in 0..3 {
                vertex[j] = (vertex[j] - (min[j] * 0.5 + max[j] * 0.5)) * 2. / extent.max(1e-8);
            }
        }
        let indices = &bytes[16 + vertices * 12 * (1 + normals + colors)..];
        let (mut device, mut ctx) = (None, None);
        unsafe {
            for driver in [D3D_DRIVER_TYPE_HARDWARE, D3D_DRIVER_TYPE_WARP] {
                let result = D3D11CreateDevice(
                    None,
                    driver,
                    Default::default(),
                    D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                    Some(&[D3D_FEATURE_LEVEL_11_0]),
                    D3D11_SDK_VERSION,
                    Some(&mut device),
                    None,
                    Some(&mut ctx),
                );
                if result.is_ok() {
                    break;
                }
                if driver == D3D_DRIVER_TYPE_WARP {
                    result?;
                }
            }
            let device = device.unwrap();
            let ctx = ctx.unwrap();
            let vertices = buffer(&device, &data, D3D11_BIND_VERTEX_BUFFER)?;
            let indices = buffer(&device, indices, D3D11_BIND_INDEX_BUFFER)?;
            let constants = buffer(&device, &[0f32; 12], D3D11_BIND_CONSTANT_BUFFER)?;
            let vs = compile(s!("vertex_main"), s!("vs_5_0"))?;
            let ps = compile(s!("pixel_main"), s!("ps_5_0"))?;
            let (mut vertex_shader, mut pixel_shader, mut layout) = (None, None, None);
            device.CreateVertexShader(&vs, None, Some(&mut vertex_shader))?;
            device.CreatePixelShader(&ps, None, Some(&mut pixel_shader))?;
            let elements = [s!("POSITION"), s!("NORMAL"), s!("COLOR")]
                .into_iter()
                .enumerate()
                .map(|(i, semantic)| D3D11_INPUT_ELEMENT_DESC {
                    SemanticName: semantic,
                    Format: DXGI_FORMAT_R32G32B32_FLOAT,
                    AlignedByteOffset: i as u32 * 12,
                    ..Default::default()
                })
                .collect::<Vec<_>>();
            device.CreateInputLayout(&elements, &vs, Some(&mut layout))?;
            let raster = |fill| -> Result<ID3D11RasterizerState> {
                let mut state = None;
                device.CreateRasterizerState(
                    &D3D11_RASTERIZER_DESC {
                        FillMode: fill,
                        CullMode: D3D11_CULL_NONE,
                        DepthBias: if fill == D3D11_FILL_WIREFRAME { -2 } else { 0 },
                        DepthClipEnable: true.into(),
                        ..Default::default()
                    },
                    Some(&mut state),
                )?;
                Ok(state.unwrap())
            };
            ctx.IASetInputLayout(layout.as_ref());
            ctx.IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            ctx.IASetVertexBuffers(0, 1, Some(&Some(vertices)), Some(&36), Some(&0));
            ctx.IASetIndexBuffer(&indices, DXGI_FORMAT_R32_UINT, 0);
            ctx.VSSetShader(vertex_shader.as_ref(), None);
            ctx.PSSetShader(pixel_shader.as_ref(), None);
            ctx.VSSetConstantBuffers(0, Some(&[Some(constants.clone())]));
            ctx.PSSetConstantBuffers(0, Some(&[Some(constants.clone())]));
            let solid = raster(D3D11_FILL_SOLID)?;
            let wire = raster(D3D11_FILL_WIREFRAME)?;
            Ok(Self {
                device,
                ctx,
                constants,
                solid,
                wire,
                count,
                target: None,
            })
        }
    }

    fn frame(&mut self, c: Camera) -> Result<RgbaImage> {
        let (w, h) = (c.width, c.height);
        if self.target.as_ref().map(|t| t.size) != Some((w, h)) {
            self.target = Some(Target::new(&self.device, w, h)?);
        }
        let t = self.target.as_ref().unwrap();
        let (sy, cy) = c.yaw.sin_cos();
        let (sp, cp) = c.pitch.sin_cos();
        let shorter = w.min(h) as f32;
        let mut uniforms = [
            sy,
            cy,
            sp,
            cp,
            c.zoom * shorter / w as f32,
            c.zoom * shorter / h as f32,
            c.x * shorter / w as f32,
            c.y * shorter / h as f32,
            c.shade as u8 as f32,
            c.flat as u8 as f32,
            (c.wire == 1) as u8 as f32,
            0.,
        ];
        let mut pixels = vec![0u8; (w * h * 4) as usize];
        unsafe {
            self.ctx
                .UpdateSubresource(&self.constants, 0, None, uniforms.as_ptr().cast(), 0, 0);
            self.ctx
                .RSSetState(if c.wire == 1 { &self.wire } else { &self.solid });
            self.ctx.RSSetViewports(Some(&[D3D11_VIEWPORT {
                Width: w as f32,
                Height: h as f32,
                MaxDepth: 1.,
                ..Default::default()
            }]));
            self.ctx
                .OMSetRenderTargets(Some(&[Some(t.view.clone())]), &t.depth);
            self.ctx
                .ClearRenderTargetView(&t.view, &[50. / 255., 50. / 255., 55. / 255., 1.]);
            self.ctx
                .ClearDepthStencilView(&t.depth, D3D11_CLEAR_DEPTH.0, 1., 0);
            self.ctx.DrawIndexed(self.count, 0, 0);
            if c.wire == 2 {
                uniforms[10] = 1.;
                self.ctx.UpdateSubresource(
                    &self.constants,
                    0,
                    None,
                    uniforms.as_ptr().cast(),
                    0,
                    0,
                );
                self.ctx.RSSetState(&self.wire);
                self.ctx.DrawIndexed(self.count, 0, 0);
            }
            self.ctx.CopyResource(&t.staging, &t.color);
            let mut mapped = D3D11_MAPPED_SUBRESOURCE::default();
            self.ctx
                .Map(&t.staging, 0, D3D11_MAP_READ, 0, Some(&mut mapped))?;
            for (y, row) in pixels.chunks_exact_mut(w as usize * 4).enumerate() {
                let src = mapped.pData.cast::<u8>().add(y * mapped.RowPitch as usize);
                row.copy_from_slice(std::slice::from_raw_parts(src, row.len()));
            }
            self.ctx.Unmap(&t.staging, 0);
        }
        Ok(RgbaImage::from_raw(w, h, pixels).unwrap()) // GPUI consumes BGRA frames.
    }
}

pub struct MeshView {
    camera: Camera,
    updates: mpsc::Sender<Camera>,
    image: Option<Arc<RenderImage>>,
    error: String,
    last: Option<Point<Pixels>>,
}
impl MeshView {
    pub fn key(&mut self, key: &str, cx: &mut Context<Self>) {
        match key {
            "n" => self.camera.flat = !self.camera.flat,
            "s" => self.camera.shade = !self.camera.shade,
            "w" => self.camera.wire = (self.camera.wire + 1) % 3,
            _ => return,
        }
        self.update();
        cx.notify();
    }
    pub fn new(bytes: Vec<u8>, cx: &mut Context<Self>) -> Self {
        let (updates, commands) = mpsc::channel::<Camera>();
        let (frames, receive) = async_channel::bounded(1);
        thread::spawn(move || {
            let work = || -> Result<()> {
                let mut renderer = Renderer::new(&bytes)?;
                while let Ok(mut camera) = commands.recv() {
                    for next in commands.try_iter() {
                        camera = next;
                    }
                    let image = renderer.frame(camera)?;
                    if frames.send_blocking(Ok(image)).is_err() {
                        break;
                    }
                }
                Ok(())
            };
            if let Err(e) = work() {
                let _ = frames.send_blocking(Err(e.to_string()));
            }
        });
        cx.spawn(async move |view, cx| {
            while let Ok(result) = receive.recv().await {
                if view
                    .update(cx, |s, cx| {
                        match result {
                            Ok(pixels) => {
                                let image = Arc::new(RenderImage::new([Frame::new(pixels)]));
                                if let Some(old) = s.image.replace(image) {
                                    cx.drop_image(old, None);
                                }
                            }
                            Err(e) => s.error = e,
                        }
                        cx.notify();
                    })
                    .is_err()
                {
                    break;
                }
            }
        })
        .detach();
        cx.on_release(|view, cx| {
            if let Some(image) = view.image.take() {
                cx.drop_image(image, None);
            }
        })
        .detach();
        let camera = Camera::default();
        let _ = updates.send(camera);
        Self {
            camera,
            updates,
            image: None,
            error: String::new(),
            last: None,
        }
    }
    fn update(&self) {
        let _ = self.updates.send(self.camera);
    }
}
impl Render for MeshView {
    fn render(&mut self, _: &mut Window, cx: &mut Context<Self>) -> impl IntoElement {
        let view = cx.weak_entity();
        div()
            .relative()
            .flex()
            .flex_col()
            .size_full()
            .child(
                div()
                    .id("mesh")
                    .relative()
                    .flex_1()
                    .min_h_0()
                    .overflow_hidden()
                    .when_some(self.image.clone(), |d, image| {
                        d.child(img(image).size_full().object_fit(ObjectFit::Contain))
                    })
                    .when(!self.error.is_empty(), |d| d.child(self.error.clone()))
                    .on_mouse_down(
                        MouseButton::Left,
                        cx.listener(|s, e: &MouseDownEvent, _, _| s.last = Some(e.position)),
                    )
                    .on_mouse_down(
                        MouseButton::Right,
                        cx.listener(|s, e: &MouseDownEvent, _, _| s.last = Some(e.position)),
                    )
                    .on_mouse_move(cx.listener(|s, e: &MouseMoveEvent, _, _| {
                        let old = s.last.replace(e.position);
                        if let (Some(old), Some(button)) = (old, e.pressed_button) {
                            let dx = f32::from(e.position.x - old.x);
                            let dy = f32::from(e.position.y - old.y);
                            match button {
                                MouseButton::Left => {
                                    s.camera.yaw += dx * 0.009;
                                    s.camera.pitch += dy * 0.009;
                                }
                                MouseButton::Right => {
                                    s.camera.x +=
                                        2. * dx / s.camera.width.min(s.camera.height) as f32;
                                    s.camera.y -=
                                        2. * dy / s.camera.width.min(s.camera.height) as f32;
                                }
                                _ => return,
                            }
                            s.update();
                        }
                    }))
                    .on_scroll(cx.listener(|s, e: &ScrollEvent, _, _| {
                        let dy = f32::from(e.delta.pixel_delta(px(20.)).y);
                        s.camera.zoom = (s.camera.zoom * (dy * 0.0015).exp()).clamp(0.07, 22.);
                        s.update();
                    }))
                    .child(
                        canvas(
                            |_, _, _| (),
                            move |bounds, _, _, cx| {
                                let width = f32::from(bounds.size.width).max(1.);
                                let height = f32::from(bounds.size.height).max(1.);
                                let scale = (1920. / width.max(height)).min(1.);
                                let (w, h) = (
                                    (width * scale).max(1.) as u32,
                                    (height * scale).max(1.) as u32,
                                );
                                let _ = view.update(cx, |s, _| {
                                    if (w, h) != (s.camera.width, s.camera.height) {
                                        s.camera.width = w;
                                        s.camera.height = h;
                                        s.update();
                                    }
                                });
                            },
                        )
                        .absolute()
                        .size_full(),
                    ),
            )
            .child(
                div()
                    .absolute()
                    .bottom(px(8.))
                    .left(px(8.))
                    .text_size(px(12.))
                    .text_color(rgb(crate::MUTED))
                    .child("左键拖动旋转 · 右键拖动平移 · 滚轮缩放 · Ctrl+W 切换线框"),
            )
    }
}
