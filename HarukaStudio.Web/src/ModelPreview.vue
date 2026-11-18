<script setup lang="ts">
import { onMounted, onUnmounted, ref, watch } from 'vue'
import { bridge } from './bridge'

const props = defineProps<{ bytes?: ArrayBuffer }>()
const canvas = ref<HTMLCanvasElement>()
const error = ref('')
let release: (() => void) | undefined

const vertexShader = `#version 300 es
in vec3 position;
in vec3 normal;
in vec3 color;
uniform vec3 center;
uniform vec2 rotation;
uniform vec2 offset;
uniform vec2 aspect;
uniform float size;
uniform float zoom;
out vec3 vertexColor;
out vec3 vertexNormal;
out vec3 viewPosition;
vec3 rotate(vec3 value) {
  float sy = sin(rotation.x), cy = cos(rotation.x);
  float sx = sin(rotation.y), cx = cos(rotation.y);
  vec3 turned = vec3(cy * value.x + sy * value.z, value.y, -sy * value.x + cy * value.z);
  return vec3(turned.x, cx * turned.y - sx * turned.z, sx * turned.y + cx * turned.z);
}
void main() {
  viewPosition = rotate((position - center) / size);
  vertexNormal = rotate(normal);
  vertexColor = color;
  gl_Position = vec4((viewPosition.xy * zoom + offset) * aspect, viewPosition.z * .2, 1.);
}`

const fragmentShader = `#version 300 es
precision highp float;
in vec3 vertexColor;
in vec3 vertexNormal;
in vec3 viewPosition;
uniform int useFaceNormal;
uniform int useShading;
uniform int useWireColor;
out vec4 result;
void main() {
  vec3 faceNormal = cross(dFdx(viewPosition), dFdy(viewPosition));
  vec3 surface = useFaceNormal == 1 || length(vertexNormal) < .001 ? faceNormal : vertexNormal;
  float light = useShading == 1 ? .35 + .65 * abs(dot(normalize(surface), normalize(vec3(-.3, .6, .7)))) : 1.;
  result = vec4(useWireColor == 1 ? vec3(.57, .74, .95) : vertexColor * light, 1.);
}`

function mountModel() {
  release?.()
  release = undefined
  error.value = ''
  const element = canvas.value
  if (!element || !props.bytes) return
  try { release = drawModel(element, props.bytes) }
  catch (reason) { error.value = reason instanceof Error ? reason.message : 'Could not preview this mesh.' }
}

function drawModel(element: HTMLCanvasElement, bytes: ArrayBuffer) {
  const [vertexCount, indexCount, normalFlag, colorFlag] = new Uint32Array(bytes, 0, 4)
  const length = vertexCount * 3
  const span = length * Float32Array.BYTES_PER_ELEMENT
  const positions = new Float32Array(bytes, 16, length)
  const normals = normalFlag ? new Float32Array(bytes, 16 + span, length) : null
  const colors = colorFlag ? new Float32Array(bytes, 16 + span * (1 + normalFlag), length) : null
  const indices = new Uint32Array(bytes, 16 + span * (1 + normalFlag + colorFlag), indexCount)
  const gl = element.getContext('webgl2')
  if (!gl) throw new Error('WebGL 2 is unavailable. You can still export this model.')
  const program = gl.createProgram()
  const vao = gl.createVertexArray()
  if (!program || !vao) throw new Error('Could not initialize the model preview.')
  const buffers: WebGLBuffer[] = []
  for (const [type, source] of [[gl.VERTEX_SHADER, vertexShader], [gl.FRAGMENT_SHADER, fragmentShader]] as const) {
    const shader = gl.createShader(type)!
    gl.shaderSource(shader, source)
    gl.compileShader(shader)
    gl.attachShader(program, shader)
    gl.deleteShader(shader)
  }
  gl.linkProgram(program)
  if (!gl.getProgramParameter(program, gl.LINK_STATUS)) {
    gl.deleteProgram(program)
    gl.deleteVertexArray(vao)
    throw new Error('Could not compile the model preview.')
  }
  gl.useProgram(program)
  gl.bindVertexArray(vao)
  function attribute(name: string, values: Float32Array | null, fallback: number) {
    const location = gl!.getAttribLocation(program!, name)
    if (values) {
      const buffer = gl!.createBuffer()!
      buffers.push(buffer)
      gl!.bindBuffer(gl!.ARRAY_BUFFER, buffer)
      gl!.bufferData(gl!.ARRAY_BUFFER, values, gl!.STATIC_DRAW)
      gl!.vertexAttribPointer(location, 3, gl!.FLOAT, false, 0, 0)
      gl!.enableVertexAttribArray(location)
    } else gl!.vertexAttrib3f(location, fallback, fallback, fallback)
  }
  attribute('position', positions, 0)
  attribute('normal', normals, 0)
  attribute('color', colors, .69)

  const triangles = gl.createBuffer()!
  buffers.push(triangles)
  gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, triangles)
  gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, indices, gl.STATIC_DRAW)
  let lines: WebGLBuffer | undefined
  function edgeBuffer() {
    if (lines) return lines
    const edges = new Uint32Array(indexCount * 2)
    for (let i = 0; i < indexCount; i += 3) {
      const [a, b, c] = indices.subarray(i, i + 3)
      edges.set([a, b, b, c, c, a], i * 2)
    }
    lines = gl!.createBuffer()!
    buffers.push(lines)
    gl!.bindBuffer(gl!.ELEMENT_ARRAY_BUFFER, lines)
    gl!.bufferData(gl!.ELEMENT_ARRAY_BUFFER, edges, gl!.STATIC_DRAW)
    return lines
  }

  const min = [Infinity, Infinity, Infinity]
  const max = [-Infinity, -Infinity, -Infinity]
  for (let i = 0; i < positions.length; i++) {
    const axis = i % 3
    min[axis] = Math.min(min[axis], positions[i])
    max[axis] = Math.max(max[axis], positions[i])
  }
  const center = min.map((value, i) => (value + max[i]) / 2)
  const size = Math.max(.00001, Math.hypot(...min.map((value, i) => value - max[i])) / 2)
  gl.uniform3f(gl.getUniformLocation(program, 'center'), center[0], center[1], center[2])
  gl.uniform1f(gl.getUniformLocation(program, 'size'), size)
  gl.enable(gl.DEPTH_TEST)
  gl.clearColor(.09, .10, .12, 1)
  const uniform = (name: string) => gl!.getUniformLocation(program!, name)
  const rotation = uniform('rotation'), offset = uniform('offset'), aspect = uniform('aspect'), zoomUniform = uniform('zoom')
  const faceNormal = uniform('useFaceNormal'), shading = uniform('useShading'), wireColor = uniform('useWireColor')
  let yaw = -.65, pitch = -.35, zoom = .8, x = 0, y = 0, wire = 0, shade = 1, face = 0
  function draw() {
    const width = Math.max(1, Math.round(element.clientWidth * devicePixelRatio))
    const height = Math.max(1, Math.round(element.clientHeight * devicePixelRatio))
    if (element.width !== width || element.height !== height) { element.width = width; element.height = height }
    gl!.viewport(0, 0, width, height)
    gl!.clear(gl!.COLOR_BUFFER_BIT | gl!.DEPTH_BUFFER_BIT)
    gl!.uniform2f(rotation, yaw, pitch)
    gl!.uniform2f(offset, x, y)
    gl!.uniform2f(aspect, Math.min(1, height / width), Math.min(1, width / height))
    gl!.uniform1f(zoomUniform, zoom)
    gl!.uniform1i(faceNormal, face)
    gl!.uniform1i(shading, shade)
    if (wire !== 1) {
      gl!.enable(gl!.POLYGON_OFFSET_FILL)
      gl!.polygonOffset(1, 1)
      gl!.uniform1i(wireColor, 0)
      gl!.bindBuffer(gl!.ELEMENT_ARRAY_BUFFER, triangles)
      gl!.drawElements(gl!.TRIANGLES, indexCount, gl!.UNSIGNED_INT, 0)
      gl!.disable(gl!.POLYGON_OFFSET_FILL)
    }
    if (wire !== 0) {
      gl!.uniform1i(wireColor, 1)
      gl!.bindBuffer(gl!.ELEMENT_ARRAY_BUFFER, edgeBuffer())
      gl!.drawElements(gl!.LINES, indexCount * 2, gl!.UNSIGNED_INT, 0)
    }
  }
  function key(key: number) {
    if (key === 87) wire = (wire + 1) % 3
    else if (key === 83) shade ^= 1
    else if (key === 78) face ^= 1
    else return
    draw()
  }
  const cleanups = new AbortController()
  const options = { signal: cleanups.signal }
  element.addEventListener('pointerdown', event => {
    if (event.button !== 0 && event.button !== 2) return
    element.focus()
    element.setPointerCapture(event.pointerId)
  }, options)
  element.addEventListener('pointermove', event => {
    if (!element.hasPointerCapture(event.pointerId)) return
    if (event.buttons & 1) { yaw += event.movementX * .009; pitch += event.movementY * .009 }
    if (event.buttons & 2) {
      const unit = 2 / Math.max(1, Math.min(element.clientWidth, element.clientHeight))
      x += event.movementX * unit
      y -= event.movementY * unit
    }
    draw()
  }, options)
  element.addEventListener('contextmenu', event => event.preventDefault(), options)
  element.addEventListener('wheel', event => {
    event.preventDefault()
    zoom = Math.max(.07, Math.min(22, zoom * Math.exp(-event.deltaY * .0015)))
    draw()
  }, { ...options, passive: false })
  element.addEventListener('keydown', event => {
    if (event.ctrlKey && /^[nsw]$/i.test(event.key)) { event.preventDefault(); key(event.key.toUpperCase().charCodeAt(0)) }
  }, options)
  const receive = ({ data }: MessageEvent) => { if (data?.type === 'modelKey') key(data.key) }
  bridge?.addEventListener('message', receive)
  const resize = new ResizeObserver(draw)
  resize.observe(element)
  draw()
  return () => {
    cleanups.abort()
    resize.disconnect()
    bridge?.removeEventListener('message', receive)
    for (const buffer of buffers) gl.deleteBuffer(buffer)
    gl.deleteVertexArray(vao)
    gl.deleteProgram(program)
  }
}

watch(() => props.bytes, mountModel)
onMounted(mountModel)
onUnmounted(() => release?.())
</script>

<template>
  <div class="model-preview">
    <canvas ref="canvas" v-show="!error" tabindex="0" aria-label="3D model preview" />
    <p v-if="error" role="status">{{ error }}</p>
    <p v-else class="model-controls">Drag to rotate · Right drag to move · Scroll to zoom · Ctrl+W wireframe</p>
  </div>
</template>

<style scoped>
.model-preview { position: relative; height: 100%; overflow: hidden; }
.model-preview canvas { display: block; width: 100%; height: 100%; touch-action: none; outline-offset: -2px; }
.model-preview p { margin: 8px; color: var(--studio-muted); font-size: 12px; }
.model-controls { position: absolute; bottom: 0; pointer-events: none; }
</style>
