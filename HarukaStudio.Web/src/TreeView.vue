<script setup lang="ts">
import { bridge } from './bridge'
import { computed, nextTick, onMounted, onUnmounted, ref } from 'vue'

import ExplorerIcon from './ExplorerIcon.vue'

interface Row {
  text: string
  selected: boolean
  depth?: number
  branch?: boolean
  expanded?: boolean
  checked?: boolean
  model?: boolean
  classId?: string
  version?: string
}

const scene = new URLSearchParams(location.search).get('view') === 'scene'
const height = 23
const viewport = ref<HTMLElement>()
const searchBox = ref<HTMLInputElement>()
const query = ref('')
const placeholder = ref('Search')
const count = ref(0)
const rows = ref<Row[]>([])
const start = ref(0)
const revision = ref(-1)
const current = ref(-1)
const indexedRows = computed(() => rows.value.map((row, offset) => ({ row, index: start.value + offset })))
let observer: ResizeObserver
let frame = 0
let wantedStart = 0
let wantedLength = 0

function send(type: string, fields: Record<string, unknown> = {}) {
  bridge?.postMessage({ type, revision: revision.value, ...fields })
}

function requestRows(force = false) {
  const el = viewport.value
  if (!el || revision.value < 0) return
  const first = Math.max(0, Math.floor(el.scrollTop / height) - 6)
  const length = Math.max(0, Math.min(count.value - first, Math.ceil(el.clientHeight / height) + 14, 512))
  if (!force && first === wantedStart && length === wantedLength) return
  wantedStart = first
  wantedLength = length
  send('treeRows', { start: first, length })
}

function onScroll() {
  if (frame) return
  frame = requestAnimationFrame(() => {
    frame = 0
    requestRows()
  })
}

function focusView() {
  if (scene) searchBox.value?.focus()
  else viewport.value?.focus()
}

async function receive(event: MessageEvent) {
  const data = event.data
  if (data?.type === 'treeFocus') {
    focusView()
  } else if (data?.type === 'treeState') {
    if (revision.value < 0) query.value = data.query
    if (revision.value !== data.revision) rows.value = []
    revision.value = data.revision
    count.value = data.count
    placeholder.value = data.placeholder
    if (current.value >= data.count) current.value = -1
    await nextTick()
    const el = viewport.value
    if (el && data.reveal >= 0) {
      current.value = data.reveal
      const top = data.reveal * height
      if (top < el.scrollTop) el.scrollTop = top
      else if (top + height > el.scrollTop + el.clientHeight) el.scrollTop = top + height - el.clientHeight
    }
    requestRows(true)
  } else if (data?.type === 'treeRows' && data.revision === revision.value && data.start === wantedStart) {
    start.value = data.start
    rows.value = data.rows
    const selected = rows.value.findIndex(row => row.selected)
    if (selected >= 0) current.value = data.start + selected
  }
}

function action(type: string, index: number) {
  if (index < 0 || index >= count.value) return
  viewport.value?.focus({ preventScroll: true })
  current.value = index
  send(type, { index })
}

function search(e: KeyboardEvent) {
  send('treeSearch', { query: query.value, shift: e.shiftKey, control: e.ctrlKey, alt: e.altKey })
}

function navigate(e: KeyboardEvent) {
  if (e.ctrlKey && /^[abgnrsw]$/i.test(e.key)) {
    e.preventDefault()
    send('treePreviewKey', { key: e.key.toUpperCase().charCodeAt(0) })
    return
  }
  if (!count.value) return
  let index = current.value
  const row = rows.value[index - start.value]
  const page = Math.max(1, Math.floor((viewport.value?.clientHeight ?? height) / height))
  switch (e.key) {
    case 'ArrowDown': index++; break
    case 'ArrowUp': index--; break
    case 'PageDown': index += page; break
    case 'PageUp': index -= page; break
    case 'Home': index = 0; break
    case 'End': index = count.value - 1; break
    case 'ArrowRight':
      if (!scene || !row?.branch) return
      if (!row.expanded) { e.preventDefault(); action('treeExpand', index); return }
      index++
      break
    case 'ArrowLeft':
      if (!scene || !row) return
      e.preventDefault()
      action(row.expanded ? 'treeExpand' : 'treeParent', index)
      return
    case ' ':
      if (!scene || !row) return
      e.preventDefault()
      action('treeCheck', index)
      return
    default: return
  }
  e.preventDefault()
  action('treeSelect', Math.max(0, Math.min(count.value - 1, index)))
}

function drop(e: DragEvent) {
  const files = Array.from(e.dataTransfer?.files ?? [])
  if (files.length) bridge?.postMessageWithAdditionalObjects?.({ type: 'treeDrop' }, files)
}

onMounted(() => {
  bridge?.addEventListener('message', receive)
  observer = new ResizeObserver(() => requestRows())
  if (viewport.value) observer.observe(viewport.value)
  send('treeReady')
  focusView()
})
onUnmounted(() => {
  observer.disconnect()
  cancelAnimationFrame(frame)
  bridge?.removeEventListener('message', receive)
})
</script>

<template>
  <main @dragover.prevent @drop.prevent="drop">
    <label v-if="scene" class="filter">
      <ExplorerIcon type="Search" />
      <input ref="searchBox" v-model="query" type="search" placeholder="Search hierarchy" :title="placeholder"
        aria-label="Search scene hierarchy" @keydown.enter.prevent="search">
    </label>
    <div v-else class="columns class-line"><span>ID</span><span>Name</span><span>Unity version</span></div>
    <div ref="viewport" class="viewport" tabindex="0" :role="scene ? 'tree' : 'listbox'"
      :aria-label="scene ? 'Scene hierarchy' : 'Asset classes'"
      :aria-activedescendant="rows[current - start] ? 'row-' + current : undefined" @scroll="onScroll" @keydown="navigate">
      <p v-if="revision >= 0 && !count" class="empty">{{ scene ? 'No scene hierarchy loaded' : 'No asset classes loaded' }}</p>
      <div class="spacer" :style="{ height: count * height + 'px' }">
        <div class="slice" :style="{ top: start * height + 'px' }">
          <div v-for="{ row, index } in indexedRows" :id="'row-' + index" :key="index"
            class="row" :class="{ selected: row.selected, 'class-line': !scene, model: row.model }"
            :role="scene ? 'treeitem' : 'option'" :aria-selected="row.selected"
            :aria-expanded="row.branch ? row.expanded : undefined"
            :aria-level="scene ? (row.depth ?? 0) + 1 : undefined" :aria-checked="scene ? row.checked : undefined"
            :style="scene ? { paddingInlineStart: (row.depth ?? 0) * 16 + 'px' } : undefined"
            @click="action('treeSelect', index)">
            <template v-if="scene">
              <button v-if="row.branch" class="twisty" type="button" tabindex="-1"
                :aria-label="row.expanded ? 'Collapse' : 'Expand'" @click.stop="action('treeExpand', index)">
                {{ row.expanded ? '▾' : '▸' }}
              </button>
              <span v-else class="twisty"></span>
              <input type="checkbox" tabindex="-1" :checked="row.checked" :aria-label="'Check ' + row.text"
                @click.stop.prevent="action('treeCheck', index)">
              <ExplorerIcon :type="row.depth === 0 ? 'Folder' : 'GameObject'" />
              <span :title="row.text">{{ row.text }}</span>
            </template>
            <template v-else>
              <span>{{ row.classId }}</span><span :title="row.text">{{ row.text }}</span><span>{{ row.version }}</span>
            </template>
          </div>
        </div>
      </div>
    </div>
  </main>
</template>

<style scoped>
:global(body) { margin: 0; }
main { height: 100dvh; display: flex; flex-direction: column; color: var(--studio-text); background: var(--studio-panel); font: 12px/1.4 "Segoe UI", sans-serif; }
* { box-sizing: border-box; }
.filter { position: relative; display: block; padding: 6px 8px; }
.filter svg { position: absolute; top: 12px; left: 14px; width: 13px; height: 13px; pointer-events: none; }
input[type=search] { width: 100%; height: 25px; padding: 2px 6px 2px 25px; border: 1px solid var(--studio-line); border-radius: 3px; color: var(--studio-text); background: var(--studio-bg); font: inherit; }
input::placeholder, .empty { color: var(--studio-muted); }
input:focus-visible, .viewport:focus-visible { outline: 1px solid var(--studio-accent); outline-offset: -1px; }
.viewport { flex: 1; min-height: 0; overflow: auto; }
.empty { margin: 12px 10px; }
.spacer { position: relative; }
.slice { position: absolute; inset-inline: 0; }
.row, .columns { height: 23px; display: flex; align-items: center; gap: 5px; white-space: nowrap; user-select: none; }
.row span { overflow: hidden; text-overflow: ellipsis; }
.row:hover { background: var(--studio-raised); }
.row.model span:last-child { color: #a8d4fa; }
.row.selected { background: var(--studio-selected); }
.row input { flex: none; margin: 0 1px 0 0; width: 12px; height: 12px; accent-color: var(--studio-accent); }
.twisty { flex: 0 0 18px; width: 18px; height: 20px; color: var(--studio-muted); background: transparent; border: none; cursor: default; }
.class-line { display: grid; grid-template-columns: 44px minmax(50px, 1fr) minmax(72px, 25%); padding: 0 8px; }
.columns { background: var(--studio-raised); color: var(--studio-muted); border-block: 1px solid var(--studio-line); }
</style>
