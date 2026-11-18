<script setup lang="ts">
import { bridge } from './bridge'
import { computed, onMounted, onUnmounted, ref } from 'vue'
import StudioIcon from './StudioIcon.vue'

interface ChromeState {
  type: 'chrome'
  resources: string[]
  preview: string[]
  resourceTab: number
  previewTab: number
}
const state = ref<ChromeState>()
const panes = computed(() => state.value ? [
  { name: 'preview', label: 'Preview', tabs: state.value.preview, active: state.value.previewTab },
  { name: 'resources', label: 'Explorer', tabs: state.value.resources, active: state.value.resourceTab }
] : [])
const compactLabels: Record<string, string> = {
  'Scene Hierarchy': 'Scene', 'Asset List': 'Assets', 'Asset Classes': 'Classes'
}

function receive({ data }: MessageEvent) {
  if (data?.type === 'chrome') state.value = data
}

function select(pane: string, index: number) {
  bridge?.postMessage({ type: 'workspaceTab', pane, index })
}

function tabKey(event: KeyboardEvent, pane: string, current: number, count: number) {
  let next: number
  switch (event.key) {
    case 'ArrowLeft': next = (current + count - 1) % count; break
    case 'ArrowRight': next = (current + 1) % count; break
    case 'Home': next = 0; break
    case 'End': next = count - 1; break
    default: return
  }
  event.preventDefault()
  const row = (event.currentTarget as HTMLElement).parentElement
  row?.querySelectorAll('button')[next]?.focus()
  select(pane, next)
}

onMounted(() => bridge?.addEventListener('message', receive))
onUnmounted(() => bridge?.removeEventListener('message', receive))
</script>

<template>
  <template v-if="state">
    <div class="workspace-tabs">
      <div v-for="pane in panes" :key="pane.name" class="pane-bar" :class="pane.name">
        <span v-if="pane.name === 'resources'" class="pane-title"><StudioIcon name="explorer" />Explorer</span>
        <div role="tablist" :aria-label="pane.label">
          <button v-for="(label, index) in pane.tabs" :key="index" role="tab" type="button"
            :aria-label="label" :title="label" :aria-selected="pane.active === index" :tabindex="pane.active === index ? 0 : -1"
            @click="select(pane.name, index)" @keydown="tabKey($event, pane.name, index, pane.tabs.length)">
            <StudioIcon v-if="pane.name === 'preview'" :name="index === 0 ? 'preview' : 'dump'" />
            {{ compactLabels[label] ?? label }}
          </button>
        </div>
      </div>
    </div>
  </template>
</template>
