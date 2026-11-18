<script setup lang="ts">
import { bridge } from './bridge'
import { computed, onMounted, onUnmounted, ref } from 'vue'
import AssetList from './AssetList.vue'

interface Command { id: string; label: string; enabled: boolean }
interface Field { id: string; label: string; value: string }
interface Controls {
  type: 'mapControls'
  buttons: Command[]
  fields: Field[]
  types: string[]
  selectedTypes: string[]
  comparisons: string[]
  compare: number
  canFilter: boolean
  canCompare: boolean
}
const controls = ref<Controls>()
const picker = ref<HTMLDialogElement>()
const checked = ref<string[]>([])
const primary = computed(() => controls.value?.buttons.filter(b => !['searchBtn', 'loadMapTwoBtn', 'clearMapTwoBtn'].includes(b.id)))
const secondary = computed(() => controls.value?.buttons.filter(b => ['loadMapTwoBtn', 'clearMapTwoBtn'].includes(b.id)))
function command(id: string) { bridge?.postMessage({ type: 'mapCommand', id }) }
function fieldInput(field: Field, event: Event) {
  field.value = (event.target as HTMLInputElement).value
  bridge?.postMessage({ type: 'mapField', id: field.id, value: field.value })
}
function openTypes() {
  if (!controls.value) return
  checked.value = [...(controls.value.selectedTypes.length ? controls.value.selectedTypes : controls.value.types)]
  picker.value?.showModal()
}
function chooseType(type: string, event: Event) {
  const all = controls.value?.types ?? []
  const on = (event.target as HTMLInputElement).checked
  if (type === 'All') {
    checked.value = on ? [...all] : []
    return
  }
  const next = new Set(checked.value)
  if (on) next.add(type)
  else next.delete(type)
  if (all.every(t => t === 'All' || next.has(t))) next.add('All')
  else next.delete('All')
  checked.value = all.filter(t => next.has(t))
}
function saveTypes() {
  if (controls.value) controls.value.selectedTypes = checked.value
  bridge?.postMessage({ type: 'mapTypes', selected: checked.value })
  picker.value?.close()
}
function compare(event: Event) {
  bridge?.postMessage({ type: 'mapCompare', index: (event.target as HTMLSelectElement).selectedIndex })
}
function receive(event: MessageEvent<unknown>) {
  const data = event.data as Controls | undefined
  if (data?.type === 'mapControls') {
    controls.value = data
  }
}
onMounted(() => {
  bridge?.addEventListener('message', receive)
  bridge?.postMessage({ type: 'mapReady' })
})
onUnmounted(() => bridge?.removeEventListener('message', receive))
</script>

<template>
  <div class="map">
    <template v-if="controls">
      <div class="toolbar" aria-label="Asset map actions">
        <button v-for="item in primary" :key="item.id" :disabled="!item.enabled" @click="command(item.id)">{{ item.label }}</button>
      </div>
      <form role="search" class="filters" @submit.prevent="command('searchBtn')">
        <input v-for="field in controls.fields" :key="field.id" :aria-label="field.label" :placeholder="field.label" :value="field.value"
          :disabled="!controls.canFilter" @input="fieldInput(field, $event)">
        <button type="button" :disabled="!controls.canFilter" @click="openTypes">Select Types</button>
        <button :disabled="!controls.canFilter">Search</button>
      </form>
      <div class="toolbar comparisons">
        <button v-for="item in secondary" :key="item.id" :disabled="!item.enabled" @click="command(item.id)">{{ item.label }}</button>
        <select aria-label="Compare asset maps" :disabled="!controls.canCompare" :value="controls.compare" @change="compare">
          <option v-for="(comparison, i) in controls.comparisons" :key="comparison" :value="i">{{ comparison }}</option>
        </select>
      </div>
      <dialog ref="picker" aria-labelledby="map-type-title">
        <h2 id="map-type-title">Select Types</h2>
        <div class="choices">
          <label v-for="type in controls.types" :key="type">
            <input type="checkbox" :checked="checked.includes(type)" @change="chooseType(type, $event)">{{ type }}
          </label>
        </div>
        <footer><button @click="saveTypes">OK</button></footer>
      </dialog>
    </template>
    <AssetList class="entries" map />
  </div>
</template>

<style scoped>
.map { display: flex; flex-direction: column; height: 100vh; overflow: hidden; font: 13px "Segoe UI", sans-serif; background: var(--studio-panel); color: var(--studio-text); }
.toolbar, .filters { display: flex; flex-wrap: wrap; gap: 5px; padding: 5px 8px; }
.toolbar:first-child { border-bottom: 1px solid var(--studio-line); }
.filters { padding-top: 8px; }
.filters input { flex: 1 1 75px; min-width: 0; }
.toolbar button, .comparisons select { flex: 0 1 auto; }
.map :is(.toolbar, .filters, dialog) :is(button, select, input:not([type=checkbox])) {
  min-height: 26px; padding: 3px 9px; border-radius: 3px; border: 1px solid var(--studio-line);
  font: inherit; color: inherit; background: var(--studio-raised);
}
.map .filters input { background: var(--studio-bg); }
.map :is(button, select):enabled:hover { border-color: var(--studio-accent); }
.map :disabled { opacity: .5; }
.comparisons { padding-bottom: 8px; border-bottom: 1px solid var(--studio-line); }
.entries { flex: 1; min-height: 0; height: auto; }
dialog { width: min(290px, 75vw); padding: 14px; color: var(--studio-text); background: var(--studio-panel); border: 1px solid var(--studio-line); border-radius: 4px; }
dialog::backdrop { background: #0007; }
dialog h2 { font-size: 15px; margin: 0 0 10px; }
.choices { max-height: 55vh; overflow: auto; }
.choices label { display: flex; align-items: center; gap: 6px; min-height: 23px; }
.choices input { margin: 0; }
footer { display: flex; justify-content: flex-end; margin-top: 12px; }
footer button { min-width: 72px; }
</style>
