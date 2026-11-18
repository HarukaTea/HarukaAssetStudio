type Payload = Record<string, unknown>
type Receiver = (event: MessageEvent) => void

const webview = window.chrome?.webview
const view = new URLSearchParams(location.search).get('view') ?? ''
const listeners = new Set<Receiver>()
const messageEvent = 'haruka-desktop-message'

interface HostWindow extends Window {
  harukaSend?: (message: Payload, objects?: File[]) => void
}

export function send(message: Payload, objects?: File[]) {
  if (!webview) return
  if (objects?.length) webview.postMessageWithAdditionalObjects?.(message, objects)
  else webview.postMessage(message)
}

if (window.parent === window) {
  if (webview) (window as HostWindow).harukaSend = send
  webview?.addEventListener('message', ({ data }) => {
    const packet = data as { view: string; payload: Payload } | null
    if (!packet?.payload) return
    if (!packet.view) {
      for (const listener of listeners) listener(new MessageEvent('message', { data: packet.payload }))
      return
    }
    const frame = document.querySelector<HTMLIFrameElement>(`iframe[data-view="${CSS.escape(packet.view)}"]`)
    frame?.contentWindow?.dispatchEvent(new MessageEvent(messageEvent, { data: packet.payload }))
  })
} else {
  window.addEventListener(messageEvent, event => {
    for (const listener of listeners) listener(event as MessageEvent)
  })
  window.addEventListener('keydown', event => {
    if (event.key === 'F10' && !event.shiftKey && ['assets', 'classes', 'scene', 'preview', 'dump', 'properties'].includes(view)) {
      event.preventDefault()
      window.parent.dispatchEvent(new KeyboardEvent('keydown', { key: 'F10', cancelable: true }))
    }
  })
}

function post(message: Payload, objects?: File[]) {
  const host = window.parent as HostWindow
  if ('x' in message && 'y' in message && window.frameElement) {
    const bounds = window.frameElement.getBoundingClientRect()
    message = { ...message, x: Number(message.x) + bounds.left, y: Number(message.y) + bounds.top }
  }
  host.harukaSend?.({ ...message, view }, objects)
}

export const bridge = (window.parent as HostWindow).harukaSend ? {
  postMessage: post,
  postMessageWithAdditionalObjects: post,
  addEventListener: (_type: 'message', listener: Receiver) => listeners.add(listener),
  removeEventListener: (_type: 'message', listener: Receiver) => listeners.delete(listener)
} : undefined
