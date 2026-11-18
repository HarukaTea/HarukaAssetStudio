interface Window {
  chrome?: {
    webview?: {
      postMessage(message: 'getVersion'): void
      addEventListener(type: 'message', listener: (event: MessageEvent<unknown>) => void): void
      removeEventListener(type: 'message', listener: (event: MessageEvent<unknown>) => void): void
    }
  }
}
