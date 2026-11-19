<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, ref, shallowRef, watch } from 'vue'
import { bridge } from './bridge'

interface Label { hash: number; text: string | null }
interface Rank { id: number; level: number; parameters: number[]; labels: Label[] }
interface TextRecord { nameHash: number | null; descHash: number | null; name: string | null; description: string | null }
interface Skill extends TextRecord { id: number; groupId?: number; slot: string; icon?: string | null; cooldown?: number | null; levels?: Rank[] | null }
interface Passive extends TextRecord { groupId: number; promoteLevel: number; id: number | null }
interface Result { type: string; revision: number; avatarId: number; depotId: number; source?: string | null; notices: string[]; skills: Skill[]; passives: Passive[] }
const props = defineProps<{ revision: number; avatarId: number; depotId: number; candidates: number[]; hasMap: boolean }>()
defineEmits<{ importMap: [] }>()
const depots = computed(() => [...new Set([props.depotId, ...props.candidates].filter(Boolean))])
const depot = ref(depots.value[0])
const result = shallowRef<Result>()
const panel = ref<HTMLElement>()
const selectedSkill = ref(0)
const selectedLevel = ref(1)
const skill = computed(() => result.value?.skills.find(s => s.id === selectedSkill.value))
const rank = computed(() => skill.value?.levels?.find(l => l.level === selectedLevel.value))
const missingText = computed(() => props.hasMap || result.value?.source ? '当前 TextMap 未收录' : '待导入简中 TextMap')
const hasMissingText = computed(() => !!result.value && (
  [...result.value.skills, ...result.value.passives].some(row =>
    (row.nameHash && !row.name) || (row.descHash && !row.description)) ||
  result.value.skills.some(s => s.levels?.some(level => level.labels.some(label => label.hash && !label.text)))
))

function request() {
  result.value = undefined
  bridge?.postMessage({ type: 'previewAvatarSkills', revision: props.revision, avatarId: props.avatarId, depotId: depot.value })
}
async function receive(event: MessageEvent) {
  const data = event.data as Result | null
  if (data?.type !== 'avatarSkills' || data.revision !== props.revision ||
      data.avatarId !== props.avatarId || data.depotId !== depot.value) return
  result.value = data
  selectedSkill.value = data.skills[0]?.id ?? 0
  await nextTick()
  panel.value?.scrollIntoView({ block: 'start' })
}
watch(depot, request)
watch(() => props.revision, request)
watch(skill, next => { selectedLevel.value = next?.levels?.[0]?.level ?? 1 })
onMounted(() => { bridge?.addEventListener('message', receive); request() })
onUnmounted(() => bridge?.removeEventListener('message', receive))

function readable(text: string) {
  return text.replace(/\\n/g, '\n').replace(/<\/?(?:i|b)>|<color=#[0-9a-f]{6,8}>|<\/color>/gi, '')
}
function formatLabel(template: string, parameters: number[]) {
  return readable(template).replace(/\{param(\d+):(I|P|F[12]P?)\}/g, (token, index: string, format: string) => {
    const n = parameters[Number(index) - 1]
    if (!Number.isFinite(n)) return token
    const percent = format.endsWith('P')
    const value = percent ? n * 100 : n
    const digits = format.startsWith('F') ? Number(format[1]) : null
    const formatted = digits == null ? String(Number(value.toFixed(9))) : value.toFixed(digits)
    return formatted + (percent ? '%' : '')
  })
}
const attributes = computed(() => {
  const row = rank.value
  if (!row) return []
  return row.labels.flatMap(label => {
    if (!label.text) return []
    const formatted = formatLabel(label.text, row.parameters)
    const separator = formatted.indexOf('|')
    return [{ hash: label.hash, name: separator < 0 ? formatted : formatted.slice(0, separator),
      value: separator < 0 ? '' : formatted.slice(separator + 1) }]
  })
})
</script>

<template>
  <section ref="panel" class="skill-panel" aria-label="角色技能">
    <label v-if="depots.length > 1">技能组
      <select v-model.number="depot" aria-label="技能组">
        <option v-for="id in depots" :key="id" :value="id">{{ id }}{{ id === props.depotId ? '（默认）' : '' }}</option>
      </select>
    </label>
    <p v-else>技能组 {{ depot }}</p>
    <p v-if="!result" role="status">正在读取客户端技能数据…</p>
    <template v-else>
      <p v-for="notice in result.notices" :key="notice">{{ notice }}</p>
      <details v-if="result.source" class="source"><summary>技能简中来源</summary><p>{{ result.source }}</p></details>
      <p v-if="hasMissingText">部分文本尚未关联，可导入同版本的简中词典。
        <button type="button" @click="$emit('importMap')">导入简中 TextMap…</button>
      </p>
      <label v-if="result.skills.length">技能
        <select v-model.number="selectedSkill" aria-label="技能">
          <option v-for="s in result.skills" :key="s.slot" :value="s.id">{{ s.slot }} · {{ s.name ?? s.id }}</option>
        </select>
      </label>
      <article v-if="skill">
        <h4>{{ skill.name ?? ('技能 ' + skill.id) }}</h4>
        <p class="description">{{ skill.description ? readable(skill.description) : missingText }}</p>
        <p class="ids">技能 {{ skill.id }} · 名称哈希 {{ skill.nameHash }} · 描述哈希 {{ skill.descHash }}</p>
        <p v-if="skill.icon || skill.cooldown != null" class="ids"><span v-if="skill.icon">{{ skill.icon }}</span>
          <span v-if="skill.cooldown != null"> · 配置冷却 {{ skill.cooldown }} 秒</span></p>
        <template v-if="skill.levels?.length">
          <label>天赋等级
            <select v-model.number="selectedLevel" aria-label="天赋等级">
              <option v-for="l in skill.levels" :value="l.level" :key="l.id">{{ l.level }} 级</option>
            </select>
          </label>
          <template v-if="rank">
            <dl v-if="attributes.length" class="attributes">
              <div v-for="a in attributes" :key="a.hash"><dt>{{ a.name }}</dt><dd>{{ a.value }}</dd></div>
            </dl>
            <p v-else>当前词典中没有可显示的倍率模板，可展开原始参数。</p>
            <details><summary>原始参数与文本哈希</summary>
              <p>天赋组 {{ skill.groupId }} · 等级记录 {{ rank.id }}</p>
              <p>paramList（从 1 开始） · {{ rank.parameters.join('，') }}</p>
              <p v-for="l in rank.labels.filter(l => l.text)" :key="l.hash">{{ l.hash }} · {{ l.text }}</p>
              <p class="ids">paramDescList · {{ rank.labels.map(l => l.hash).join('，') }}</p>
            </details>
          </template>
        </template>
        <p v-else-if="skill.groupId">天赋组 {{ skill.groupId }} 未找到等级记录。</p>
      </article>
      <details v-if="result.passives.length"><summary>固有天赋（{{ result.passives.length }}）</summary>
        <section v-for="p in result.passives" :key="p.groupId">
          <h4>{{ p.name ?? ('天赋组 ' + p.groupId) }} <small v-if="p.promoteLevel">突破等级 {{ p.promoteLevel }}</small></h4>
          <p class="description">{{ p.description ? readable(p.description) : missingText }}</p>
          <p class="ids">天赋组 {{ p.groupId }} · 名称哈希 {{ p.nameHash ?? '未知' }} · 描述哈希 {{ p.descHash ?? '未知' }}</p>
        </section>
      </details>
      <p v-if="!result.skills.length && !result.passives.length && !result.notices.length">该技能组没有非空的主动或固有技能槽。</p>
    </template>
  </section>
</template>

<style scoped>
.skill-panel { margin: 8px 0; padding: 8px 12px; border-left: 2px solid var(--studio-line); }
p, h4, details { margin: 5px 0; }
small, .ids { color: var(--studio-muted); font-weight: 400; }
label { display: block; margin: 6px 0; }
select, button { color: var(--studio-text); background: var(--studio-raised); border: 1px solid var(--studio-line); padding: 2px 5px; font: inherit; max-width: 100%; }
.description, .source p { white-space: pre-line; }
.attributes { margin: 5px 0; max-width: 42em; }
.attributes div { display: flex; justify-content: space-between; gap: 1em; padding: 3px 0; border-bottom: 1px solid var(--studio-line); }
dd { margin: 0; text-align: end; font-variant-numeric: tabular-nums; }
summary { cursor: pointer; }
</style>
