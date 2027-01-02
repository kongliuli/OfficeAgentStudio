// src/Studio.Web.Core/core/realtime.js
// Lightweight WebSocket client (/ws/canvas) for live cursors, approvals, commits, and modality RPCs

export class StudioRealtimeClient {
  /**
   * @param {object} options
   * @param {string} options.workspaceId
   * @param {string} [options.wsUrl]
   * @param {(state: 'connecting'|'online'|'reconnecting'|'offline') => void} [options.onStatus]
   * @param {(msg: object) => void} [options.onMessage]
   * @param {(tag: string, detail: any) => void} [options.onTrace]
   */
  constructor(options) {
    this.workspaceId = options.workspaceId || 'default';
    this.wsUrl = options.wsUrl || null;
    this.onStatus = options.onStatus || (() => {});
    this.onMessage = options.onMessage || (() => {});
    this.onTrace = options.onTrace || (() => {});
    this._ws = null;
    this._closed = false;
    this._reconnectTimer = null;
    this._attempt = 0;
  }

  _resolveUrl() {
    if (this.wsUrl) return this.wsUrl;
    if (typeof location === 'undefined') return '';
    const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
    return `${proto}//${location.host}/ws/canvas?workspaceId=${encodeURIComponent(this.workspaceId)}`;
  }

  connect() {
    if (typeof WebSocket === 'undefined') {
      this.onStatus('offline');
      return;
    }
    this._closed = false;
    const url = this._resolveUrl();
    if (!url) {
      this.onStatus('offline');
      return;
    }

    this.onStatus(this._attempt === 0 ? 'connecting' : 'reconnecting');
    try {
      const ws = new WebSocket(url);
      this._ws = ws;

      ws.addEventListener('open', () => {
        this._attempt = 0;
        this.onStatus('online');
        this.onTrace('ws.open', { workspaceId: this.workspaceId });
      });

      ws.addEventListener('message', (ev) => {
        let msg = null;
        try {
          msg = JSON.parse(ev.data);
        } catch {
          return;
        }
        this.onMessage(msg);
      });

      ws.addEventListener('close', () => {
        this._ws = null;
        if (this._closed) return;
        this.onStatus('reconnecting');
        const delay = Math.min(10000, 1000 * Math.pow(1.5, Math.min(this._attempt++, 6)));
        this._reconnectTimer = setTimeout(() => this.connect(), delay);
      });

      ws.addEventListener('error', () => {
        this.onTrace('ws.error', { workspaceId: this.workspaceId });
      });
    } catch {
      this.onStatus('offline');
    }
  }

  send(payload) {
    if (this._ws && this._ws.readyState === WebSocket.OPEN) {
      this._ws.send(JSON.stringify(payload));
      return true;
    }
    return false;
  }

  disconnect() {
    this._closed = true;
    if (this._reconnectTimer) {
      clearTimeout(this._reconnectTimer);
      this._reconnectTimer = null;
    }
    if (this._ws) {
      try {
        this._ws.close();
      } catch { /* ignore */ }
      this._ws = null;
    }
  }
}
