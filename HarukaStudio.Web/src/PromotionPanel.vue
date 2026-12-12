<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, ref, shallowRef, watch } from 'vue'
import { bridge } from './bridge'

interface Material {
  id: number; count: number; name: string | null; icon: string | null; description: string | null
  nameHash?: number | null; descHash?: number | null
  sources: string[]; dungeons: { id: number; name: string | null; nameHash?: number | null }[]
  sourceHashes: number[]; offset: number | null; sourceOffset: number | null
}
interface Stage {
  level: number; coinCost: number; unlockMaxLevel: number; requiredPlayerLevel: number
  offset: number; items: Material[]
}
interface Result {
  type: string; revision: number; kind: 'avatar' | 'weapon'; id: number; groupId: number
  stages: Stage[]; notices: string[]; source: string | null; tableSource: string
}
const props = defineProps<{ revision: number; kind: 'avatar' | 'weapon'; id?: number; groupId?: number }>()
defineEmits<{ importMap: [] }>()
const result = shallowRef<Result>()
const panel = ref<HTMLElement>()
const selectedLevel = ref(1)
const stage = computed(() => result.value?.stages.find(s => s.level === selectedLevel.value))
const missingText = computed(() => result.value?.stages.some(s => s.items.some(item =>
  !item.name || (item.descHash && !item.description) ||
  item.dungeons.some(d => !d.name)
)))
const number = (value: number) => value.toLocaleString('zh-CN')
const hex = (value: number | null) => value == null ? '未定位' : '0x' + value.toString(16).toUpperCase().padStart(4, '0')
const readable = (text: string) => text.replace(/\\n/g, '\n').replace(/<\/?(?:i|b)>|<color=#[0-9a-f]{6,8}>|<\/color>/gi, '')

function request() {
  result.value = undefined
  bridge?.postMessage({ type: 'previewPromotions', revision: props.revision, kind: props.kind,
    ...(props.groupId != null ? { groupId: props.groupId } : { id: props.id }) })
}
async function receive(event: MessageEvent) {
  const data = event.data as Result | null
  if (data?.type !== 'nativePromotions' || data.revision !== props.revision || data.kind !== props.kind ||
      (props.groupId != null ? data.groupId !== props.groupId : data.id !== props.id)) return
  result.value = data
  selectedLevel.value = data.stages.some(s => s.level === 1) ? 1 : data.stages[0]?.level ?? 0
  await nextTick()
  panel.value?.scrollIntoView({ block: 'start' })
}
watch(() => [props.revision, props.kind, props.id, props.groupId], request)
onMounted(() => { bridge?.addEventListener('message', receive); request() })
onUnmounted(() => bridge?.removeEventListener('message', receive))
</script>

<template>
  <section ref="panel" class="promotion-panel" :aria-label="kind === 'avatar' ? '角色突破材料' : '武器突破材料'">
    <p v-if="!result" role="status">正在读取突破材料与获取途径…</p>
    <template v-else>
      <p>突破组 {{ result.groupId }}</p>
      <p v-for="notice in result.notices" :key="notice">{{ notice }}</p>
      <details v-if="result.source || result.tableSource" class="source"><summary>数据与简中来源</summary>
        <p v-if="result.tableSource">{{ result.tableSource }}</p><p v-if="result.source">{{ result.source }}</p>
      </details>
      <p v-if="missingText">部分材料或获取途径尚未关联原文，可导入同版本的简中词典。
        <button type="button" @click="$emit('importMap')">导入简中 TextMap…</button>
      </p>
      <label v-if="result.stages.length">突破阶段
        <select v-model.number="selectedLevel" aria-label="突破阶段">
          <option v-for="s in result.stages" :key="s.level" :value="s.level">
            {{ s.level === 0 ? '初始阶段' : '突破 ' + s.level }} · 等级上限 {{ s.unlockMaxLevel }}
          </option>
        </select>
      </label>
      <template v-if="stage">
        <p>等级上限 {{ stage.unlockMaxLevel }}<span v-if="stage.requiredPlayerLevel"> · 所需冒险等阶 {{ stage.requiredPlayerLevel }}</span>
          · 摩拉 {{ number(stage.coinCost) }}</p>
        <p v-if="!stage.items.length">本阶段没有配置材料消耗。</p>
        <article v-for="item in stage.items" :key="item.id" class="material">
          <h4>{{ item.name ?? ('材料 ' + item.id) }} <span>× {{ number(item.count) }}</span></h4>
          <p v-if="item.description" class="description">{{ readable(item.description) }}</p>
          <p v-if="!item.name" class="muted">名称未关联<span v-if="item.nameHash"> · 文本哈希 {{ item.nameHash }}</span></p>
          <h5>游戏内获取途径</h5>
          <ul v-if="item.sources.length"><li v-for="(source, index) in item.sources" :key="index">{{ readable(source) }}</li></ul>
          <p v-if="!item.sources.length">{{ item.sourceHashes.length ? '未获得可显示的获取途径文本，可核对下方哈希或补充同版本词典。' : '当前材料来源配置未提供文字说明。' }}</p>
          <p v-for="dungeon in item.dungeons" :key="dungeon.id">秘境 · {{ dungeon.name ?? ('ID ' + dungeon.id) }}
            <span v-if="!dungeon.name && dungeon.nameHash" class="muted"> · 文本哈希 {{ dungeon.nameHash }}</span></p>
          <details><summary>字段与关联证据</summary>
            <p>材料 ID {{ item.id }} · 数量 {{ item.count }} · 材料记录 {{ hex(item.offset) }}</p>
            <p v-if="item.nameHash || item.descHash">名称哈希 {{ item.nameHash ?? '未提供' }} · 描述哈希 {{ item.descHash ?? '未提供' }}</p>
            <p v-if="item.icon">图标 {{ item.icon }}</p>
            <p>来源字段偏移 {{ hex(item.sourceOffset) }}</p>
            <p v-if="item.sourceHashes.length">来源文本哈希 {{ item.sourceHashes.join('，') }}</p>
            <p v-if="item.dungeons.length">秘境 ID {{ item.dungeons.map(d => d.id).join('，') }}</p>
          </details>
        </article>
        <details><summary>突破记录证据</summary>
          <p>突破组 {{ result.groupId }} · 阶段 {{ stage.level }} · 记录偏移 {{ hex(stage.offset) }}</p>
        </details>
      </template>
      <p v-else-if="!result.notices.length">未找到可解析的突破记录。</p>
    </template>
  </section>
</template>

<style scoped>
.promotion-panel { margin: 8px 0; padding: 8px 12px; border-left: 2px solid var(--studio-line); }
p, h4, h5, details { margin: 5px 0; }
.material { padding: 8px 0; border-top: 1px solid var(--studio-line); }
h4 { display: flex; justify-content: space-between; gap: 16px; max-width: 42em; }
h5 { font: inherit; font-weight: 600; }
.muted { color: var(--studio-muted); }
label { display: block; margin: 6px 0; }
select, button { color: var(--studio-text); background: var(--studio-raised); border: 1px solid var(--studio-line); padding: 2px 5px; font: inherit; max-width: 100%; }
.description, .source p, li { white-space: pre-line; }
.source p, details p { overflow-wrap: anywhere; }
ul { margin: 5px 0; padding-left: 20px; }
summary { cursor: pointer; }
</style>
