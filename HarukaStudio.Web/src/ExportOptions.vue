<script setup lang="ts">
import { bridge } from './bridge'
import { computed, onMounted, onUnmounted, ref } from 'vue'

interface Field {
  kind: 'check' | 'radio' | 'select' | 'combo' | 'hex' | 'number'
  value: boolean | number
  text?: string
  options?: string[]
  title?: string
  min?: number
  max?: number
  step?: number
}

const fields = ref<Record<string, Field>>({})
const groups = [
  { title: 'Export', names: ['assetGroupOptions', 'restoreExtensionName', 'openAfterExport', 'minimalAssetMap',
    'converttexture', 'tobmp', 'topng', 'tojpg', 'totga', 'enableHDR', 'convertAudio', 'encrypted', 'key'] },
  { title: 'Unity types', names: ['typesComboBox', 'canParseCheckBox', 'canExportCheckBox'] },
  { title: 'UV mapping', names: ['uvsComboBox', 'uvTypesComboBox', 'uvEnabledCheckBox'] },
  { title: 'Texture mapping', names: ['texNameComboBox', 'texTypeComboBox'] },
  { title: 'FBX', names: ['fbxFormat', 'fbxVersion', 'exportAllNodes', 'exportMaterials', 'exportSkins', 'exportAnimations',
    'exportBlendShape', 'collectAnimations', 'castToBone', 'eulerFilter', 'filterPrecision', 'boneSize', 'scaleFactor'] }
]
const labels: Record<string, string> = {
  assetGroupOptions: 'Group exported assets by', typesComboBox: 'Unity type', uvsComboBox: 'UV channel',
  uvTypesComboBox: 'Mapping', texNameComboBox: 'Texture name', texTypeComboBox: 'Mapping', key: 'Key (hex)',
  fbxFormat: 'FBX format', fbxVersion: 'FBX version', filterPrecision: 'Filter precision', boneSize: 'Bone size', scaleFactor: 'Scale factor'
}
const sections = computed(() => groups.map(group => ({
  title: group.title,
  inputs: group.names.filter(id => fields.value[id]).map(id => ({ id, field: fields.value[id] }))
})))

function send(type: string, data: Record<string, unknown> = {}) { bridge?.postMessage({ type, ...data }) }

function update(id: string, field: Field, event: Event) {
  const input = event.target as HTMLInputElement | HTMLSelectElement
  if (!input.checkValidity()) return
  let value: boolean | number | string
  switch (field.kind) {
    case 'check':
    case 'radio': value = (input as HTMLInputElement).checked; break
    case 'number':
    case 'select': value = Number(input.value); break
    case 'hex': value = parseInt(input.value, 16); break
    default: value = input.value
  }
  send('optionsSet', { field: id, value })
}

function save() {
  if (document.activeElement instanceof HTMLInputElement) document.activeElement.blur()
  send('optionsSave')
}

function receive({ data }: MessageEvent) {
  if (data?.type !== 'optionsState') return
  fields.value = data.fields
}
function keys(event: KeyboardEvent) {
  if (event.key === 'Escape') { event.preventDefault(); send('optionsCancel') }
}
onMounted(() => {
  bridge?.addEventListener('message', receive)
  window.addEventListener('keydown', keys)
  send('optionsReady')
})
onUnmounted(() => {
  bridge?.removeEventListener('message', receive)
  window.removeEventListener('keydown', keys)
})
</script>

<template>
  <form @submit.prevent="save">
    <div class="settings">
      <fieldset v-for="group in sections" :key="group.title">
        <legend>{{ group.title }}</legend>
        <label v-for="{ id, field } in group.inputs" :key="id" :title="field.title" :class="field.kind">
          <template v-if="field.kind === 'check' || field.kind === 'radio'">
            <input :type="field.kind === 'radio' ? 'radio' : 'checkbox'" :name="field.kind === 'radio' ? 'imageFormat' : id"
              :checked="Boolean(field.value)" @change="update(id, field, $event)">
            {{ field.text }}
          </template>
          <template v-else>
            <span>{{ labels[id] }}</span>
            <select v-if="field.kind === 'select'" :name="id" :value="field.value" @change="update(id, field, $event)">
              <option v-for="(option, index) in field.options" :key="index" :value="index">{{ option }}</option>
            </select>
            <template v-else-if="field.kind === 'combo'">
              <input :list="id" :name="id" :value="field.text" @change="update(id, field, $event)">
              <datalist :id="id"><option v-for="option in field.options" :key="option" :value="option"></option></datalist>
            </template>
            <input v-else-if="field.kind === 'hex'" type="text" required pattern="(0[xX])?[0-9a-fA-F]{1,2}" :name="id"
              :value="Number(field.value).toString(16).toUpperCase()" @change="update(id, field, $event)">
            <input v-else type="number" required :name="id" :value="Number(field.value)" :min="field.min" :max="field.max"
              :step="field.step" @change="update(id, field, $event)">
          </template>
        </label>
        <div v-if="group.title === 'Texture mapping'" class="actions">
          <button type="button" @click="send('optionsAddTexture')">Add</button>
          <button type="button" @click="send('optionsRemoveTexture')">Remove</button>
        </div>
      </fieldset>
    </div>
    <footer>
      <button type="button" @click="send('optionsReset')">Reset</button>
      <button type="submit">OK</button>
      <button type="button" @click="send('optionsCancel')">Cancel</button>
    </footer>
  </form>
</template>

<style>
* { box-sizing: border-box; }
html, body, #app, form { height: 100%; margin: 0; }
form { display: flex; flex-direction: column; background: var(--studio-bg); color: var(--studio-text); font: 13px/1.4 "Segoe UI", sans-serif; }
.settings { flex: 1; min-height: 0; overflow-y: auto; padding: 12px 16px; }
fieldset { min-width: 0; margin: 0 0 12px; padding: 7px 12px 10px; border: 1px solid var(--studio-line); background: var(--studio-panel); }
legend { padding: 0 5px; font-weight: 600; }
label { display: flex; align-items: center; gap: 5px; min-height: 28px; }
label.radio { display: inline-flex; margin-inline-end: 12px; }
label:not(.radio, .check) { display: grid; grid-template-columns: minmax(8em, 40%) 1fr; }
input, select, button { font: inherit; }
input[type=number], input[type=text], input[list], select { min-width: 0; width: 100%; min-height: 24px; padding: 2px 6px; border: 1px solid var(--studio-line); border-radius: 3px; background: var(--studio-bg); color: inherit; }
input[type=checkbox], input[type=radio] { margin: 0 3px 0 0; }
.actions, footer { display: flex; gap: 7px; margin-top: 5px; }
button { min-width: 64px; min-height: 27px; color: inherit; border: 1px solid var(--studio-line); border-radius: 3px; background: var(--studio-raised); }
button:hover { border-color: var(--studio-accent); }
button[type=submit] { border-color: var(--studio-accent); background: var(--studio-selected); }
footer { padding: 9px 16px; background: var(--studio-panel); border-top: 1px solid var(--studio-line); }
footer button:first-child { margin-inline-end: auto; }
@media (min-width: 820px) {
  .settings { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 12px; align-content: start; align-items: start; }
  fieldset { margin: 0; }
}
</style>
