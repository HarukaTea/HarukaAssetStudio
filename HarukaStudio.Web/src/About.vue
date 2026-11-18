<script setup lang="ts">
import { bridge } from './bridge'
import { nextTick, onMounted, onUnmounted, ref } from 'vue'
import logo from '../../HarukaStudio.Desktop/Resources/as.png'

interface Cell { text: string; link: string | null; column: number; span: number }
interface About {
  type: 'about'
  title: string
  version: string
  description: string
  info: Cell[][]
  credits: Cell[][]
  notice: string
  license: string
}

const about = ref<About>()
const tabs = ['Info', 'License'] as const
const active = ref<(typeof tabs)[number]>('Info')

function receive(event: MessageEvent<unknown>) {
  const data = event.data as About | null
  if (data?.type !== 'about') return
  about.value = data
  nextTick(() => document.getElementById('tab-' + active.value)?.focus())
}

function tabKey(event: KeyboardEvent) {
  if (!['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key)) return
  event.preventDefault()
  active.value = event.key === 'Home' ? 'Info' : event.key === 'End' ? 'License' : active.value === 'Info' ? 'License' : 'Info'
  nextTick(() => document.getElementById('tab-' + active.value)?.focus())
}

function close() {
  bridge?.postMessage({ type: 'aboutClose' })
}

function key(event: KeyboardEvent) {
  if (event.key === 'Escape') close()
  if (event.key !== 'Tab') return
  const controls = document.querySelectorAll<HTMLElement>('button:not([tabindex="-1"]), section[tabindex="0"]')
  const first = controls[0]
  const last = controls[controls.length - 1]
  if (first && event.shiftKey && document.activeElement === first) {
    event.preventDefault()
    last.focus()
  } else if (last && !event.shiftKey && document.activeElement === last) {
    event.preventDefault()
    first.focus()
  }
}
onMounted(() => {
  bridge?.addEventListener('message', receive)
  bridge?.postMessage({ type: 'aboutReady' })
  window.addEventListener('keydown', key)
})
onUnmounted(() => {
  bridge?.removeEventListener('message', receive)
  window.removeEventListener('keydown', key)
})
</script>

<template>
  <main v-if="about">
    <header>
      <img :src="logo" alt="" width="50" height="50">
      <div><h1>{{ about.title }}</h1><span>{{ about.version }}</span></div>
    </header>
    <nav role="tablist" aria-label="关于">
      <button v-for="tab in tabs" :id="'tab-' + tab" :key="tab" type="button" role="tab"
        :aria-selected="active === tab" :tabindex="active === tab ? 0 : -1" aria-controls="about-content"
        @click="active = tab" @keydown="tabKey">{{ tab === 'Info' ? '简介' : '许可证' }}</button>
    </nav>
    <section id="about-content" role="tabpanel" :aria-labelledby="'tab-' + active" tabindex="0">
      <template v-if="active === 'Info'">
        <p>{{ about.description }}</p>
        <template v-for="group in [{ title: '版本', rows: about.info }, { title: '特别鸣谢', rows: about.credits }]" :key="group.title">
          <h2>{{ group.title }}</h2>
          <div v-for="(row, index) in group.rows" :key="index" class="row">
            <div v-for="cell in row" :key="cell.column" :style="{ gridColumn: cell.column + ' / span ' + cell.span }">
              <button v-if="cell.link" type="button" role="link" class="link"
                :aria-label="cell.text + (cell.column > 1 ? ' (' + row[0].text + ')' : '')"
                @click="bridge?.postMessage({ type: 'aboutLink', id: cell.link })">{{ cell.text }}</button>
              <span v-else>{{ cell.text }}</span>
            </div>
          </div>
        </template>
        <p><strong>界面字体</strong> 梦源黑体简体版 W17</p>
        <p class="notice">{{ about.notice }}</p>
      </template>
      <pre v-else>{{ about.license }}</pre>
    </section>
    <footer><button type="button" @click="close">关闭</button></footer>
  </main>
</template>

<style>
html, body, #app, main { margin: 0; height: 100%; }
body { background: var(--studio-panel); color: var(--studio-text); font: 13px/1.45 var(--studio-font); }
main { display: flex; flex-direction: column; }
header { display: flex; align-items: center; gap: 12px; padding: 14px; }
header img { object-fit: contain; }
h1 { margin: 0; font-weight: 600; font-size: 18px; }
header span, .notice { color: var(--studio-muted); }
nav { display: flex; padding: 0 12px; gap: 2px; border-bottom: 1px solid var(--studio-line); }
button { font: inherit; color: inherit; }
[role="tab"] { border: 0; background: none; padding: 6px 12px; }
[role="tab"][aria-selected="true"] { box-shadow: inset 0 -2px var(--studio-accent); font-weight: 600; }
section { padding: 0 14px; flex: 1; min-height: 0; overflow: auto; background: var(--studio-bg); }
h2 { font-size: 14px; margin: 16px 0 5px; }
.row { display: grid; grid-template-columns: 1fr 1.1fr 1fr; gap: 8px; padding: 3px 0; }
.link { color: var(--studio-accent); text-decoration: underline; padding: 0; border: 0; text-align: start; background: none; cursor: pointer; }
.notice { margin: 16px 0; }
pre { font: 13px/1.5 var(--studio-mono); white-space: pre-wrap; overflow-wrap: anywhere; }
footer { padding: 8px 14px; border-top: 1px solid var(--studio-line); text-align: right; }
footer button { min-width: 70px; padding: 3px 8px; border-radius: 3px; border: 1px solid var(--studio-line); background: var(--studio-raised); }
:focus-visible { outline: 2px solid var(--studio-accent); outline-offset: -2px; }
</style>
