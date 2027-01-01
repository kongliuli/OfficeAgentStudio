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

  // ── Agent Skills (v2.1.0 13+ SKILL.md) ──
  listSkills({ appKind = '', includeDisabled = true } = {}) {
    const qs = new URLSearchParams({ includeDisabled: String(includeDisabled) });
    if (appKind) qs.set('appKind', appKind);
    return this._json(`/api/skills?${qs}`);
  }

  loadSkill(name, referencePath = '') {
    const qs = new URLSearchParams();
    if (referencePath) qs.set('referencePath', referencePath);
    const suffix = qs.toString() ? `?${qs}` : '';
    return this._json(`/api/skills/${encodeURIComponent(name)}${suffix}`);
  }

  toggleSkill(name, enabled) {
    return this._json(`/api/skills/${encodeURIComponent(name)}/toggle`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ enabled: Boolean(enabled) })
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
}
