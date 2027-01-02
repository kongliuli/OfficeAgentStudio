// src/Studio.Web.Core/core/api-client.js
// Shared REST & XHR Upload Client for OfficeAgentStudio v2.1.0 Backend Endpoints

import { t } from './i18n.js';

export class StudioApiClient {
  /**
   * @param {object} [options]
   * @param {string} [options.apiBase]
   * @param {typeof fetch} [options.fetchImpl]
   */
  constructor(options = {}) {
    this.apiBase = String(options.apiBase || '').replace(/\/+$/, '');
    this._fetch = options.fetchImpl || (typeof fetch === 'function' ? fetch.bind(globalThis) : null);
  }

  url(path) {
    return `${this.apiBase}${path}`;
  }

  async _json(path, init = undefined) {
    if (!this._fetch) {
      throw new Error('Fetch implementation is unavailable.');
    }
    const res = await this._fetch(this.url(path), init);
    let data = null;
    try {
      data = await res.json();
    } catch {
      data = null;
    }
    if (!res.ok) {
      const err = new Error(data?.error || `HTTP ${res.status}`);
      err.status = res.status;
      err.payload = data;
      throw err;
    }
    return data;
  }

  // ── Workspace & Documents ──
  setActiveKinds(workspaceId, documentKinds) {
    return this._json('/api/workspace/active-kinds', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ workspaceId, documentKinds })
    });
  }

  listDocuments() {
    return this._json('/api/workspace/documents');
  }

  uploadDocument({ file, workspaceId, branchId, onProgress }) {
    return new Promise((resolve, reject) => {
      const form = new FormData();
      form.append('file', file);
      form.append('workspaceId', workspaceId);
      form.append('branchId', branchId);

      const xhr = new XMLHttpRequest();
      xhr.open('POST', this.url('/api/workspace/documents/upload'), true);
      xhr.upload.addEventListener('progress', (e) => {
        if (e.lengthComputable && e.total > 0 && typeof onProgress === 'function') {
          onProgress(e.loaded / e.total);
        }
      });
      xhr.addEventListener('load', () => {
        let payload = {};
        try {
          payload = JSON.parse(xhr.responseText || '{}');
        } catch { /* ignore */ }
        if (xhr.status >= 200 && xhr.status < 300) {
          resolve(payload);
        } else {
          reject(new Error(payload.error || `HTTP ${xhr.status}`));
        }
      });
      xhr.addEventListener('error', () => reject(new Error(t('import.err.network'))));
      xhr.addEventListener('abort', () => reject(new Error(t('import.err.abort'))));
      xhr.send(form);
    });
  }

  // ── AI Chat ──
  sendChat(payload) {
    return this._json('/api/chat', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload)
    });
  }

  /**
   * Streams /api/chat over SSE (text/event-stream) with seamless fallback to non-streaming JSON.
   * @param {object} payload
   * @param {object} [handlers]
   * @param {object} [options]
   * @param {AbortSignal} [options.signal]
   */
  async sendChatStream(payload, handlers = {}, options = {}) {
    if (!this._fetch) {
      throw new Error('Fetch implementation is unavailable.');
    }

    const res = await this._fetch(this.url('/api/chat'), {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        Accept: 'text/event-stream, application/json'
      },
      body: JSON.stringify({ ...payload, stream: true }),
      signal: options.signal
    });

    if (!res.ok) {
      let data = null;
      try {
        data = await res.json();
      } catch {
        data = null;
      }
      const err = new Error(data?.error || `HTTP ${res.status}`);
      err.status = res.status;
      err.payload = data;
      throw err;
    }

    const contentType = String(res.headers?.get?.('content-type') || '').toLowerCase();
    if (!contentType.includes('text/event-stream') || !res.body || typeof res.body.getReader !== 'function') {
      const data = await res.json();
      handlers.onDone?.(data);
      return data;
    }

    const reader = res.body.getReader();
    const decoder = new TextDecoder('utf-8');
    let buffer = '';
    let assembledReply = '';
    const collectedSteps = [];
    let finalResponse = null;

    const dispatchEvent = (eventName, rawData) => {
      if (!rawData) return;
      let parsed = null;
      try {
        parsed = JSON.parse(rawData);
      } catch {
        return;
      }
      const evt = {
        ...parsed,
        type: parsed.type || eventName || 'message'
      };

      handlers.onEvent?.(evt);

      switch (evt.type) {
        case 'thinking':
          handlers.onThinking?.(evt);
          break;
        case 'text_delta':
          if (typeof evt.delta === 'string') {
            assembledReply += evt.delta;
          }
          handlers.onTextDelta?.(evt);
          break;
        case 'tool_start':
          handlers.onToolStart?.(evt);
          break;
        case 'tool_complete':
          collectedSteps.push({
            toolName: evt.toolName,
            friendlyLabel: evt.friendlyLabel,
            status: evt.status,
            summary: evt.summary ?? null,
            targetAnchor: evt.targetAnchor ?? null,
            phase: evt.phase ?? null,
            commitId: evt.commitId ?? null,
            sheetName: evt.sheetName ?? null,
            snapshotJson: evt.snapshotJson ?? null
          });
          handlers.onToolComplete?.(evt);
          break;
        case 'canvas_motion':
          handlers.onCanvasMotion?.(evt);
          break;
        case 'approval_required':
          handlers.onApprovalRequired?.(evt);
          break;
        case 'done':
          finalResponse = {
            reply: evt.reply ?? assembledReply,
            steps: Array.isArray(evt.steps) ? evt.steps : collectedSteps,
            pendingApproval: evt.pendingApproval ?? null,
            beforeCommitId: evt.beforeCommitId ?? null,
            finalCommitId: evt.finalCommitId ?? null
          };
          handlers.onDone?.(finalResponse);
          break;
        case 'error': {
          handlers.onError?.(evt);
          const err = new Error(evt.message || t('chat.requestFailed'));
          err.streamEvent = evt;
          throw err;
        }
        default:
          break;
      }
    };

    const flushBuffer = (finalFlush = false) => {
      const normalized = buffer.replace(/\r\n/g, '\n');
      const frames = normalized.split('\n\n');
      buffer = finalFlush ? '' : (frames.pop() ?? '');

      for (const frame of frames) {
        if (!frame.trim()) continue;
        let eventName = '';
        const dataLines = [];
        for (const line of frame.split('\n')) {
          if (line.startsWith(':')) continue;
          if (line.startsWith('event:')) {
            eventName = line.slice(6).trim();
          } else if (line.startsWith('data:')) {
            dataLines.push(line.slice(5).trimStart());
          }
        }
        if (dataLines.length > 0) {
          dispatchEvent(eventName, dataLines.join('\n'));
        }
      }
    };

    try {
      while (true) {
        const { value, done } = await reader.read();
        if (done) break;
        buffer += decoder.decode(value, { stream: true });
        flushBuffer(false);
      }
      buffer += decoder.decode();
      flushBuffer(true);
    } finally {
      try {
        reader.releaseLock();
      } catch { /* ignore */ }
    }

    return finalResponse ?? {
      reply: assembledReply,
      steps: collectedSteps,
      pendingApproval: null,
      beforeCommitId: null,
      finalCommitId: null
    };
  }

  // ── Approvals ──
  listApprovals(workspaceId, status = 'pending') {
    const qs = new URLSearchParams({ workspaceId, status });
    return this._json(`/api/approvals?${qs}`);
  }

  decideApproval(approvalId, approve, note = '') {
    return this._json(`/api/approvals/${encodeURIComponent(approvalId)}/decide`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ approve, note })
    });
  }

  // ── LayerFS Version Graph ──
  getGitGraph({ workspaceId, documentId, limit = 60 }) {
    const qs = new URLSearchParams({ workspaceId, documentId, limit: String(limit) });
    return this._json(`/api/git/graph?${qs}`);
  }

  getGitSnapshot({ workspaceId, commitId }) {
    const qs = new URLSearchParams({ workspaceId, commitId });
    return this._json(`/api/git/snapshot?${qs}`);
  }

  getGitDiff({ workspaceId, baseCommitId, targetCommitId }) {
    const qs = new URLSearchParams({ workspaceId, baseCommitId, targetCommitId });
    return this._json(`/api/git/diff?${qs}`);
  }

  rollbackGit({ workspaceId, branchId, targetCommitId }) {
    return this._json('/api/git/rollback', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ workspaceId, branchId, targetCommitId })
    });
  }

  createGitBranch(payload) {
    return this._json('/api/git/branch', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload)
    });
  }

  createGitCheckpoint(payload) {
    return this._json('/api/git/checkpoint', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload)
    });
  }

  // ── Agent Skills (v2.1.0+ SKILL.md + Local CRUD / Quick Trigger / MCP Exposure) ──
  listSkills({ appKind = '', includeDisabled = true, mcpOnly = false, quickTriggerOnly = false } = {}) {
    const qs = new URLSearchParams({ includeDisabled: String(includeDisabled) });
    if (appKind) qs.set('appKind', appKind);
    if (mcpOnly) qs.set('mcpOnly', 'true');
    if (quickTriggerOnly) qs.set('quickTriggerOnly', 'true');
    return this._json(`/api/skills?${qs}`);
  }

  loadSkill(name, referencePath = '') {
    const qs = new URLSearchParams();
    if (referencePath) qs.set('referencePath', referencePath);
    const suffix = qs.toString() ? `?${qs}` : '';
    return this._json(`/api/skills/${encodeURIComponent(name)}${suffix}`);
  }

  createSkill(payload) {
    return this._json('/api/skills', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload)
    });
  }

  updateSkill(name, payload) {
    return this._json(`/api/skills/${encodeURIComponent(name)}`, {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload)
    });
  }

  deleteSkill(name) {
    return this._json(`/api/skills/${encodeURIComponent(name)}`, {
      method: 'DELETE'
    });
  }

  toggleSkill(name, enabled) {
    return this._json(`/api/skills/${encodeURIComponent(name)}/toggle`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ enabled: Boolean(enabled) })
    });
  }

  updateSkillConfig(name, config) {
    return this._json(`/api/skills/${encodeURIComponent(name)}/config`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(config)
    });
  }

  importSkill({ name, markdownContent }) {
    return this._json('/api/skills/import', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ name, markdownContent })
    });
  }

  // ── Multi-Cursor Presence ──
  listCursors(workspaceId) {
    const qs = new URLSearchParams({ workspaceId });
    return this._json(`/api/canvas/cursors?${qs}`);
  }

  upsertCursors(workspaceId, cursors) {
    return this._json('/api/canvas/cursors', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ workspaceId, cursors })
    });
  }

  clearCursors(workspaceId) {
    const qs = new URLSearchParams({ workspaceId });
    return this._json(`/api/canvas/cursors?${qs}`, { method: 'DELETE' });
  }

  // ── LLM Diagnostics & Vision (v3.1) ──
  getLlmStatus({ probe = false, locale = '' } = {}) {
    const qs = new URLSearchParams();
    if (probe) qs.set('probe', 'true');
    if (locale) qs.set('locale', locale);
    const suffix = qs.toString() ? `?${qs}` : '';
    return this._json(`/api/llm/status${suffix}`);
  }

  probeLlm(payload = {}) {
    return this._json('/api/llm/probe', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload || {})
    });
  }

  analyzeVision(payload) {
    return this._json('/api/llm/vision', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload)
    });
  }

  // ── Cross-Product Structured Handoff (v3.1) ──
  exportHandoff(productKind, params = {}) {
    const qs = new URLSearchParams();
    for (const [k, v] of Object.entries(params || {})) {
      if (v !== undefined && v !== null && String(v).trim() !== '') {
        qs.set(k, String(v));
      }
    }
    const suffix = qs.toString() ? `?${qs}` : '';
    return this._json(`/api/${encodeURIComponent(productKind)}/handoff${suffix}`);
  }

  importHandoff(productKind, payload) {
    return this._json(`/api/${encodeURIComponent(productKind)}/handoff/import`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload)
    });
  }
}
