<script setup lang="ts">
import { bridge } from './bridge'
import { nextTick, onMounted, onUnmounted, ref, shallowRef } from 'vue'
import ModelPreview from './ModelPreview.vue'
import BinDataPreview from './BinDataPreview.vue'
import type { BinDataReport } from './BinDataPreview.vue'

interface AudioState {
  status: string
  time: string
  frequency: string
  position: number
  positionMax: number
  durationMs: number
  volume: number
  volumeMax: number
  loop: boolean
  pauseLabel: string
  attribution: string
}

interface Preview {
  type: 'preview'
  mode: 'background' | 'image' | 'font' | 'text' | 'class' | 'dump' | 'audio' | 'model' | 'bindata'
  revision: number
  url: string
  label: string
  info: string
  sample: string
  width: number
  audio: AudioState | null
}

const preview = shallowRef<Preview>()
const text = ref('')
const model = shallowRef<ArrayBuffer>()
const binData = shallowRef<BinDataReport>()
const audio = shallowRef<AudioState | null>(null)
const seekDraft = ref<number | null>(null)
let request: AbortController | undefined
let face: FontFace | undefined
const fontSizes = [16, 12, 18, 24, 36, 48, 60, 72]

function shown(revision: number) {
  if (preview.value?.revision === revision)
    bridge?.postMessage({ type: 'previewShown', revision })
}

async function receive(event: MessageEvent<unknown>) {
  const data = event.data as Preview | { type: 'audioState'; revision: number; audio: AudioState } | null
  if (data?.type === 'audioState') {
    if (preview.value?.mode === 'audio' && preview.value.revision === data.revision) audio.value = data.audio
    return
  }
  if (data?.type !== 'preview') return
  request?.abort()
  request = new AbortController()
  const { signal } = request
  if (face) document.fonts.delete(face)
  face = undefined
  preview.value = data
  audio.value = data.audio
  seekDraft.value = null
  text.value = ''
  model.value = undefined
  binData.value = undefined
  if (data.mode === 'image') return
  if (data.mode === 'audio' || data.mode === 'background') {
    await nextTick()
    shown(data.revision)
    return
  }
  try {
    const response = await fetch(data.url, { signal })
    if (!response.ok) return
    if (data.mode === 'font') {
      const loaded = await new FontFace('AssetPreview', await response.arrayBuffer()).load()
      if (signal.aborted) return
      face = loaded
      document.fonts.add(face)
    } else if (data.mode === 'model') {
      const bytes = await response.arrayBuffer()
      if (signal.aborted) return
      model.value = bytes
    } else if (data.mode === 'bindata') {
      const report: BinDataReport = await response.json()
      if (signal.aborted) return
      binData.value = report
    } else {
      const contents = await response.text()
      if (signal.aborted) return
      text.value = contents
    }
    await nextTick()
    shown(data.revision)
  } catch {
    // The original control stays visible if Chromium cannot display this asset.
  }
}

function command(action: string, value?: number) {
  if (preview.value?.mode === 'audio')
    bridge?.postMessage({ type: 'audioCommand', revision: preview.value.revision, action, value })
}

function seek(event: Event) {
  command('seek', (event.target as HTMLInputElement).valueAsNumber)
  seekDraft.value = null
}

function timestamp(ms: number) {
  const seconds = Math.floor(ms / 1000) % 60
  const fraction = Math.floor(ms / 10) % 100
  return `${Math.floor(ms / 60000)}:${String(seconds).padStart(2, '0')}.${String(fraction).padStart(2, '0')}`
}

function channel(event: KeyboardEvent) {
  if (preview.value?.mode !== 'image' || !event.ctrlKey || event.altKey || event.metaKey || event.shiftKey) return
  const key = event.key.toUpperCase()
  if (!['R', 'G', 'B', 'A'].includes(key)) return
  event.preventDefault()
  bridge?.postMessage({ type: 'previewChannel', key: key.charCodeAt(0), revision: preview.value.revision })
}

function contextMenu(event: MouseEvent) {
  if (preview.value?.mode !== 'image') return
  event.preventDefault()
  bridge?.postMessage({ type: 'previewImageMenu', revision: preview.value.revision, x: event.clientX, y: event.clientY })
}

function drop(event: DragEvent) {
  const files = Array.from(event.dataTransfer?.files ?? [])
  if (files.length) bridge?.postMessageWithAdditionalObjects?.({ type: 'previewDrop' }, files)
}

onMounted(() => {
  bridge?.addEventListener('message', receive)
  bridge?.postMessage({ type: 'previewReady' })
  window.addEventListener('keydown', channel)
})
onUnmounted(() => {
  request?.abort()
  if (face) document.fonts.delete(face)
  bridge?.removeEventListener('message', receive)
  window.removeEventListener('keydown', channel)
})
</script>

<template>
  <main v-if="preview" :key="preview.revision" :class="['preview', preview.mode]"
    @contextmenu="contextMenu" @dragover.prevent @drop.prevent="drop">
    <template v-if="preview.mode === 'background'">
      <div class="floor" aria-hidden="true"><div class="grid-plane"></div></div>
      <section class="welcome">
        <svg class="asset-cube" aria-hidden="true" viewBox="0 0 56 60" fill="none" stroke-linejoin="round" stroke-width="1.5">
          <path fill="var(--cube-top)" d="m28 4 22 12.5L28 29 6 16.5Z"/>
          <path fill="var(--cube-left)" d="m6 16.5 22 12.5v26L6 42.5Z"/>
          <path fill="var(--cube-right)" d="M50 16.5v26L28 55V29Z"/>
        </svg>
        <h1>{{ preview.label || '资源预览' }}</h1>
        <p>{{ preview.label ? '打开「序列化数据」查看此资源的内容。' : '拖入文件，或在资源浏览区选择资源。' }}</p>
        <button class="viewport-action" type="button"
          @click="bridge?.postMessage({ type: preview.label ? 'previewInspect' : 'previewOpenFiles', revision: preview.revision })">
          <svg v-if="!preview.label" width="15" height="15" viewBox="0 0 16 16" fill="none" stroke="currentColor" aria-hidden="true">
            <path d="M2 5.5v-2h4.3l1.6 1.7h5.6v2M2 7h12.5l-1.7 6H2Z" stroke-linejoin="round"/>
          </svg>
          {{ preview.label ? '查看序列化数据' : '打开文件…' }}
        </button>
      </section>
    </template>
    <template v-else-if="preview.mode === 'image'">
      <img :src="preview.url" :alt="preview.label"
        :style="{ width: preview.width + 'px' }" draggable="false" @load="shown(preview.revision)">
    </template>
    <ModelPreview v-else-if="preview.mode === 'model'" :bytes="model" />
    <BinDataPreview v-else-if="preview.mode === 'bindata' && binData" :report="binData" :revision="preview.revision"
      @import-map="bridge?.postMessage({ type: 'previewImportTextMap', revision: preview.revision })" />
    <div v-else-if="preview.mode === 'font'" class="sample">
      <p v-for="(line, index) in preview.sample.trim().split(/\r?\n\s*\r?\n/)" :key="index"
        :style="{ fontSize: (fontSizes[index] ?? 16) + 'pt' }">{{ line }}</p>
    </div>
    <section v-else-if="preview.mode === 'audio' && audio" class="player" aria-label="音频播放">
      <div class="audio-state">
        <span role="status">{{ audio.status }}</span>
        <span>{{ audio.frequency }}</span>
        <output>{{ seekDraft === null ? audio.time : timestamp(audio.durationMs * seekDraft / audio.positionMax) + ' / ' + timestamp(audio.durationMs) }}</output>
      </div>
      <input type="range" aria-label="播放进度" min="0" :max="audio.positionMax" :value="seekDraft ?? audio.position"
        @input="seekDraft = ($event.target as HTMLInputElement).valueAsNumber" @change="seek"
        @pointercancel="seekDraft = null" @blur="seekDraft = null">
      <div class="audio-controls">
        <button type="button" @click="command('play')">播放</button>
        <button type="button" @click="command('pause')">{{ audio.pauseLabel }}</button>
        <button type="button" @click="command('stop')">停止</button>
        <button type="button" :aria-pressed="audio.loop" @click="command('loop')">循环</button>
        <label>音量 <input type="range" min="0" :max="audio.volumeMax" :value="audio.volume"
          @input="command('volume', ($event.target as HTMLInputElement).valueAsNumber)"></label>
      </div>
      <small>{{ audio.attribution }}</small>
    </section>
    <textarea v-else readonly spellcheck="false" wrap="off" :aria-label="preview.mode === 'dump' ? '资源序列化数据' : '预览'"
      :value="text" />
    <pre v-if="preview.info" class="info">{{ preview.info }}</pre>
  </main>
</template>

<style>
html, body, #app { height: 100%; margin: 0; }
body { font-family: var(--studio-font); background: var(--studio-bg); color: var(--studio-text); }
.preview { position: relative; height: 100%; overflow: auto; }
.preview.image, .preview.background {
  display: grid;
  grid-template: minmax(0, 1fr) / minmax(0, 1fr);
  place-items: center;
}
.preview.image {
  background-color: var(--studio-bg);
  background-image: repeating-conic-gradient(var(--studio-raised) 0 25%, transparent 0 50%);
  background-size: 20px 20px;
}
.preview.background {
  overflow: hidden;
  isolation: isolate;
  background: radial-gradient(ellipse at 50% 54%, var(--studio-stripe), var(--studio-bg) 84%);
}
.floor { position: absolute; z-index: -1; inset: 45% 0 0; overflow: hidden; perspective: 280px; perspective-origin: 50% 0; }
.grid-plane {
  position: absolute; left: -125%; top: 0; width: 350%; height: 230%;
  transform-origin: center top; transform: rotateX(55deg);
  --grid-line: color-mix(in srgb, var(--studio-secondary) 12%, transparent);
  background-image: linear-gradient(var(--grid-line) 1px, transparent 1px), linear-gradient(90deg, var(--grid-line) 1px, transparent 1px);
  background-size: 27px 27px;
  mask-image: linear-gradient(to bottom, transparent 0, #000b 30%, #000 55%);
}
.welcome {
  position: relative; top: -6%; max-width: min(80%, 420px); text-align: center;
  --cube-top: var(--studio-selected); --cube-left: var(--studio-panel); --cube-right: var(--studio-raised);
}
.asset-cube { width: 49px; height: 53px; stroke: var(--studio-accent); }
.viewport-action svg { color: var(--studio-accent); }
.welcome h1 { margin: 14px 0 5px; font-size: 19px; line-height: 1.28; font-weight: 600; overflow-wrap: anywhere; }
.welcome p { margin: 0; font-size: 13px; line-height: 1.5; color: var(--studio-muted); }
.viewport-action, .audio-controls button {
  display: inline-flex; align-items: center; justify-content: center; gap: 7px;
  padding: 5px 11px; border: 1px solid var(--studio-line); border-radius: 4px;
  font: 500 13px/1.35 var(--studio-font); background: var(--studio-raised); color: var(--studio-text); cursor: pointer;
}
.viewport-action { margin-top: 15px; border-color: color-mix(in srgb, var(--studio-accent) 52%, var(--studio-line)); }
.viewport-action:hover, .audio-controls button:hover { border-color: var(--studio-accent); }
button:focus-visible, input:focus-visible { outline: 2px solid var(--studio-accent); outline-offset: 2px; }
.preview img { max-width: 100%; max-height: 100%; min-height: 0; min-width: 0; object-fit: contain; }
.preview textarea {
  display: block;
  box-sizing: border-box;
  width: 100%;
  height: 100%;
  padding: 5px 7px;
  resize: none;
  border: 0;
  outline-offset: -2px;
  background: var(--studio-bg);
  color: var(--studio-text);
  font: 13px/1.45 var(--studio-mono);
}
.info {
  position: absolute;
  top: 4px;
  left: 5px;
  max-width: calc(100% - 10px);
  margin: 0;
  padding: 3px 6px;
  white-space: pre-wrap;
  pointer-events: none;
  background: color-mix(in srgb, var(--studio-panel) 90%, transparent);
  font: 12px/1.4 var(--studio-font);
}
.sample { padding: 4px 8px; font-family: AssetPreview; }
.sample p { margin: 0 0 .6em; line-height: normal; white-space: pre; }
.preview.audio { display: grid; place-items: center; }
.player { box-sizing: border-box; width: min(100%, 450px); padding: 38px 16px 16px; font-size: 13px; }
.audio-state, .audio-controls { display: flex; align-items: center; flex-wrap: wrap; gap: 8px; }
.audio-state output { margin-inline-start: auto; font-variant-numeric: tabular-nums; }
.player > input { width: 100%; margin: 8px 0 12px; }
.audio-controls button { min-height: 28px; }
.audio-controls button[aria-pressed="true"] { background: var(--studio-selected); border-color: var(--studio-accent); }
.audio-controls label { display: flex; align-items: center; gap: 4px; margin-inline-start: auto; }
.audio-controls input { width: 66px; }
.player small { display: block; margin-top: 14px; color: var(--studio-muted); }

@media (prefers-reduced-motion: no-preference) {
  .welcome { animation: preview-enter 180ms var(--studio-motion-out); }
  .viewport-action, .audio-controls button {
    transition: background-color 110ms ease-out, border-color 110ms ease-out;
  }
}

@keyframes preview-enter {
  from { opacity: .55; transform: translateY(5px); }
  to { opacity: 1; transform: translateY(0); }
}
</style>
