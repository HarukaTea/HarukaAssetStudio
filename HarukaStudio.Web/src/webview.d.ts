interface Window {
  chrome?: {
    webview?: {
      postMessage(message: unknown): void
      postMessageWithAdditionalObjects?(message: unknown, objects: File[]): void
      addEventListener(type: 'message', listener: (event: MessageEvent<unknown>) => void): void
      removeEventListener(type: 'message', listener: (event: MessageEvent<unknown>) => void): void
    }
  }
}
