<script setup lang="ts">
import { bridge } from './bridge'
import { computed, onMounted, onUnmounted, ref } from 'vue'

interface Selection {
  type: 'properties'
  title: string
  data: Record<string, string>
  source: Record<string, string>
}

const selection = ref<Selection>()
const filter = ref('')
const sections = computed(() => {
  const needle = filter.value.trim().toLowerCase()
  const current = selection.value
  if (!current) return []
  return [{ name: 'Data', values: current.data }, { name: 'Source', values: current.source }]
    .map(({ name, values }) => ({ name, rows: Object.entries(values).filter(([label, value]) =>
      label.toLowerCase().includes(needle) || value.toLowerCase().includes(needle)) }))
    .filter(group => group.rows.length)
})
function drop(event: DragEvent) {
  const files = Array.from(event.dataTransfer?.files ?? [])
  if (files.length) bridge?.postMessageWithAdditionalObjects?.({ type: 'inspectorDrop' }, files)
}
function receive({ data }: MessageEvent) {
  if (data?.type !== 'properties') return
  selection.value = data
}
onMounted(() => {
  bridge?.addEventListener('message', receive)
  bridge?.postMessage({ type: 'inspectorReady' })
})
onUnmounted(() => bridge?.removeEventListener('message', receive))
</script>

<template>
  <main @dragover.prevent @drop.prevent="drop">
    <header>
      <svg aria-hidden="true" viewBox="0 0 16 16"><path d="M2 4.5h3m3 0h6M2 11.5h7m3 0h2"/><circle cx="6.5" cy="4.5" r="1.5"/><circle cx="10.5" cy="11.5" r="1.5"/></svg>
      <h1>Properties</h1>
      <span class="selection" :title="selection?.title">{{ selection?.title }}</span>
    </header>
    <label class="filter">
      <svg aria-hidden="true" viewBox="0 0 16 16"><circle cx="6.8" cy="6.8" r="4.3"/><path d="m10 10 3.5 3.5"/></svg>
      <input v-model="filter" aria-label="Filter properties" placeholder="Filter properties" type="search">
    </label>
    <div class="values">
      <details v-for="section in sections" :key="section.name" open>
        <summary>{{ section.name }}</summary>
        <dl>
          <div v-for="[label, value] in section.rows" :key="label"><dt>{{ label }}</dt><dd :title="value">{{ value }}</dd></div>
        </dl>
      </details>
      <p v-if="!sections.length">{{ selection && Object.keys(selection.data).length ? 'No matching properties' : 'Select an item in Explorer to view its properties.' }}</p>
    </div>
  </main>
</template>

<style scoped>
:global(body) { margin: 0; }
main { height: 100dvh; display: flex; flex-direction: column; overflow: hidden; color: var(--studio-text); background: var(--studio-panel); font: 12px/1.4 "Segoe UI", sans-serif; }
header { display: flex; align-items: center; gap: 7px; flex: none; height: 31px; padding: 0 10px; background: var(--studio-raised); border-bottom: 1px solid var(--studio-line); }
svg { width: 15px; height: 15px; flex: none; fill: none; stroke: currentColor; stroke-width: 1.5; stroke-linecap: round; }
header svg { color: var(--studio-muted); }
h1 { margin: 0; font: 600 12px/1.3 "Segoe UI", sans-serif; }
.selection, dd { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.selection { color: var(--studio-muted); margin-left: 4px; }
.filter { position: relative; display: block; flex: none; padding: 6px 8px; }
.filter svg { position: absolute; top: 12px; left: 14px; width: 13px; height: 13px; color: var(--studio-muted); pointer-events: none; }
input { box-sizing: border-box; width: 100%; height: 25px; padding: 0 6px 0 25px; background: var(--studio-bg); border: 1px solid var(--studio-line); border-radius: 3px; color: var(--studio-text); font: inherit; }
input::placeholder { color: var(--studio-muted); }
input:focus-visible { outline: 1px solid var(--studio-accent); outline-offset: -1px; }
.values { min-height: 0; overflow: auto; flex: 1; }
summary { padding: 4px 10px; font-weight: 600; background: var(--studio-raised); border-block: 1px solid var(--studio-line); cursor: pointer; user-select: none; }
dl { margin: 0; }
dl div { display: grid; grid-template-columns: minmax(66px, 38%) 1fr; border-bottom: 1px solid var(--studio-line); }
dt, dd { margin: 0; padding: 4px 8px; }
dt { color: var(--studio-muted); border-right: 1px solid var(--studio-line); }
dd { user-select: all; }
p { margin: 12px 10px; color: var(--studio-muted); }
</style>
