// src/Studio.Web.Core/core/shell.js
// Unified Zero-Build StudioShell Orchestrator (no #app-launcher, no ?app= routing)

import { el, clear } from './dom.js';
import { EventBus } from './events.js';
import { t, getLocale, toggleLocale, onLocaleChange, applyI18nToDom } from './i18n.js';
import { createModalityAdapter } from './adapter.js';
import { StudioApiClient } from './api-client.js';
import { StudioRealtimeClient } from './realtime.js';
import { TopbarController } from '../components/topbar.js';
import { StageOverlaysController } from '../components/approval-banner.js';
import { SettingsModalController, loadModelConfig } from '../components/settings-modal.js';
import { ReplayCapsuleEngine } from '../components/replay-capsule.js';
import { RightPanelController } from '../components/right-panel.js';
import { ChatPanelController } from '../components/chat-panel.js';
import { VersionGraphPanelController, describeSemanticDiffOp } from '../components/version-graph.js';
import { SkillsTabController } from '../components/skills-panel.js';
import { CursorsTabController } from '../components/cursors-panel.js';

export class StudioShell {
  /**
   * @param {object} options
   * @param {HTMLElement} options.container - Root container to mount the shell into
   * @param {object} options.adapter - Product modality adapter (ExcelAgent, WordAgent, PdfAgent, PptAgent)
   * @param {string} [options.workspaceId]
   * @param {string} [options.documentId]
   * @param {string} [options.branchId]
   * @param {StudioApiClient} [options.apiClient]
   * @param {string} [options.apiBase]
   * @param {boolean} [options.enableRealtime]
   * @param {string} [options.initialTab]
   */
  constructor(options) {
    if (!options?.container) {
      throw new Error('StudioShell requires a target container HTMLElement.');
    }
    this.container = options.container;
    this.adapter = createModalityAdapter(options.adapter);
    this.workspaceId = options.workspaceId || `studio-${this.adapter.kind}`;
    this.documentId = options.documentId || this.adapter.defaultDocId;
    this.branchId = options.branchId || 'main';
    this.enableRealtime = options.enableRealtime !== false;
    this.apiClient = options.apiClient || new StudioApiClient({ apiBase: options.apiBase || '' });
    this.events = new EventBus();

    this._lastReplaySession = null;
    this._timelineSeq = 0;
    this._dragDepth = 0;
    this._disposers = [];

    this._mountShell(options.initialTab || 'assistant');
  }

  _mountShell(initialTab) {
    clear(this.container);

    // 1. Topbar (48px)
    this.topbar = new TopbarController({
      adapter: this.adapter,
      onSelectDocument: (docId) => void this._switchDocument(docId),
      onImportFile: (file) => void this._handleFileUpload(file),
      onExport: () => void this._handleExport(),
      onReplay: () => void this._handleTopbarReplay(),
      onToggleLocale: () => toggleLocale(),
      onOpenSettings: () => this.settingsModal.open(),
      onTogglePanel: () => this.rightPanel.toggleOpen()
    });

    // 2. Canvas Stage + Mount Point
    this.canvasMountEl = el('div', { className: 'oas-canvas-mount' });
    this.canvasStageEl = el('main', { className: 'oas-canvas-stage' }, this.canvasMountEl);

    // 3. Stage Overlays (Approval Banner, Drop, Import Progress, Toast)
    this.overlays = new StageOverlaysController({
      stageEl: this.canvasStageEl,
      adapter: this.adapter,
      onDecideApproval: (id, approve) => void this._decideApproval(id, approve)
    });

    // 4. Bottom Floating Replay Capsule + Multi-Cursor Canvas Engine
    this.replayEngine = new ReplayCapsuleEngine({
      stageEl: this.canvasStageEl,
      adapter: this.adapter,
      onCursorsUpdated: (cursors, overlayVisible) => {
        this.rightPanel.setCursorCount(cursors.length);
        this.cursorsPanel.render(cursors, overlayVisible);
      }
    });

    // 5. Unified Right-Side Docked 4-Tab Contextual Panel
    this.rightPanel = new RightPanelController({
      initialTab,
      extraTabs: this.adapter.extraTabs,
      onTabChange: (tabId) => {
        this.events.emit('tab:change', { tabId });
        if (tabId === 'versions') void this.refreshTimeline();
        if (tabId === 'skills') void this.refreshSkills();
        if (tabId === 'cursors') {
          this.cursorsPanel.render(this.replayEngine.getActiveCursors(), this.replayEngine.overlayVisible);
        }
      },
      onOpenChange: (open) => {
        this.shellEl.classList.toggle('is-panel-collapsed', !open);
        this.topbar.setPanelOpen(open);
        setTimeout(() => {
          window.dispatchEvent(new Event('resize'));
          this.replayEngine.refreshCursorPositions();
        }, 50);
      }
    });

    // Tab 1: AI Assistant
    this.chatPanel = new ChatPanelController({
      container: this.rightPanel.getPanelContainer('assistant'),
      adapter: this.adapter,
      onSend: (text, skill) => this._handleChatSend(text, skill),
      onOpenSettings: () => this.settingsModal.open(),
      onDecideApproval: (id, approve, msg) => this._decideApproval(id, approve, msg),
      onReplaySession: (session) => void this.playRealSessionReplay(session),
      onReplayDemo: () => void this.replayEngine.play(this.replayEngine.buildDemoFrames(), {
        title: t('replay.demoTitle', { product: this.adapter.getProductName() })
      }),
      getAvailableSkills: () => this.skillsPanel?.skills || []
    });

    // Tab 2: LayerFS Version Graph
    this.versionPanel = new VersionGraphPanelController({
      container: this.rightPanel.getPanelContainer('versions'),
      onSwitchBranch: (branchId) => void this._switchBranch(branchId),
      onForkBranch: (fromCommitId) => void this._forkBranch(fromCommitId),
      onSaveCheckpoint: () => void this._saveCheckpoint(),
      onCompareCommits: (baseId, targetId) => this._compareCommits(baseId, targetId),
      onRestoreCommit: (commit, title, time) => void this._restoreCommit(commit, title, time),
      onReplayCommit: (commit, title) => void this._replayCommit(commit, title)
    });

    // Tab 3: Agent Skills Library
    this.skillsPanel = new SkillsTabController({
      container: this.rightPanel.getPanelContainer('skills'),
      appKind: this.adapter.kind,
      apiClient: this.apiClient,
      onUseSkill: (skillName) => {
        this.rightPanel.selectTab('assistant');
        this.chatPanel.insertSkillCommand(skillName);
      },
      onSkillsChanged: (skills) => {
        this.chatPanel.setQuickTriggerSkills(skills);
      }
    });

    // Tab 4: Live Multi-Cursors Presence
    this.cursorsPanel = new CursorsTabController({
      container: this.rightPanel.getPanelContainer('cursors'),
      adapter: this.adapter,
      onJumpToCursor: (cursor) => {
        this.adapter.jumpToAnchor(cursor.anchor, cursor);
        this.replayEngine.refreshCursorPositions();
      },
      onToggleOverlay: () => this.replayEngine.setOverlayVisible(!this.replayEngine.overlayVisible),
      onRunDemo: () => void this._runMultiCursorDemo(),
      onClearAll: () => void this._clearAllCursors()
    });

    // 6. Settings Modal
    this.settingsModal = new SettingsModalController({
      mountTarget: document.body,
      apiClient: this.apiClient,
      onSave: () => {
        this.chatPanel.updateModelBadge();
        this.events.emit('settings:saved', loadModelConfig());
      }
    });

    // Assemble Shell
    const workspaceBody = el('div', { className: 'oas-workspace-body' },
      this.canvasStageEl,
      this.rightPanel.resizerEl,
      this.rightPanel.root
    );

    this.shellEl = el('div', { className: 'oas-shell' },
      this.topbar.root,
      workspaceBody
    );

    this.container.appendChild(this.shellEl);

    // Wire Drag-and-Drop, Keyboard Escape, Resize, and Live Locale Subscription
    this._bindGlobalHandlers();

    // Update page title & initial i18n
    this._updateDocumentTitle();
    applyI18nToDom(this.shellEl);
    applyI18nToDom(this.settingsModal.root);

    // Mount product modality adapter into canvas stage
    const adapterContext = {
      workspaceId: this.workspaceId,
      get documentId() { return shellSelf.documentId; },
      get branchId() { return shellSelf.branchId; },
      apiClient: this.apiClient,
      events: this.events,
      replayEngine: this.replayEngine,
      topbar: this.topbar,
      rightPanel: this.rightPanel,
      showToast: (msg, tone) => this.overlays.showToast(msg, tone),
      appendTrace: (tag, detail) => this.settingsModal.appendTrace(tag, detail),
      refreshTimeline: () => this.refreshTimeline(),
      refreshDocumentCatalog: () => this.refreshDocumentCatalog(),
      refreshApprovals: () => this.refreshApprovals(),
      selectTab: (tabId) => this.rightPanel.selectTab(tabId),
      setTabCount: (tabId, count) => this.rightPanel.setTabCount(tabId, count),
      getPanelContainer: (tabId) => this.rightPanel.getPanelContainer(tabId),
      setDocumentId: (docId) => this.setDocumentId(docId),
      setSyncState: (state) => this.topbar.setSyncState(state),
      syncCursors: (cursors) => this.replayEngine.syncCursors(cursors),
      animateLivePointer: (evt) => this.replayEngine.animateLivePointer(evt),
      dispatchAiPrompt: (prompt) => this.dispatchAiPrompt(prompt),
      saveCheckpoint: (message, silent) => this._saveCheckpointDirect(message, silent)
    };
    const shellSelf = this;

    if (typeof this.adapter.renderTopbarExtras === 'function') {
      const extras = this.adapter.renderTopbarExtras(adapterContext);
      if (extras) {
        this.topbar.setExtras(extras);
        applyI18nToDom(this.topbar.root);
      }
    }

    Promise.resolve(this.adapter.mount(this.canvasMountEl, adapterContext)).catch((err) => {
      this.settingsModal.appendTrace('adapter.mount.err', String(err));
    });

    // Connect realtime WebSocket if enabled
    if (this.enableRealtime) {
      this.realtime = new StudioRealtimeClient({
        workspaceId: this.workspaceId,
        onStatus: (state) => this.topbar.setSyncState(state),
        onMessage: (msg) => void this._handleRealtimeMessage(msg),
        onTrace: (tag, detail) => this.settingsModal.appendTrace(tag, detail)
      });
      this.realtime.connect();
    } else {
      this.topbar.setSyncState('offline');
    }

    // Initial data hydration (safe when backend is offline/mocked)
    void this._bootstrapData();
  }

  _bindGlobalHandlers() {
    const onKeyDown = (ev) => {
      if (ev.key === 'Escape') {
        if (this.settingsModal.isOpen) {
          ev.preventDefault();
          this.settingsModal.close();
          return;
        }
        if (this.replayEngine.isPlaying) {
          ev.preventDefault();
          void this.replayEngine.stop();
        }
      }
    };
    document.addEventListener('keydown', onKeyDown);
    this._disposers.push(() => document.removeEventListener('keydown', onKeyDown));

    const onResize = () => this.replayEngine.refreshCursorPositions();
    window.addEventListener('resize', onResize);
    this._disposers.push(() => window.removeEventListener('resize', onResize));

    // Drag-and-drop import on canvas stage
    const onDragEnter = (e) => {
      if (e.dataTransfer?.types?.includes('Files')) {
        e.preventDefault();
        this._dragDepth++;
        this.overlays.setDropVisible(true);
      }
    };
    const onDragOver = (e) => {
      if (e.dataTransfer?.types?.includes('Files')) e.preventDefault();
    };
    const onDragLeave = () => {
      this._dragDepth = Math.max(0, this._dragDepth - 1);
      if (this._dragDepth === 0) this.overlays.setDropVisible(false);
    };
    const onDrop = (e) => {
      e.preventDefault();
      this._dragDepth = 0;
      this.overlays.setDropVisible(false);
      const file = e.dataTransfer?.files?.[0];
      if (file) void this._handleFileUpload(file);
    };
    this.canvasStageEl.addEventListener('dragenter', onDragEnter);
    this.canvasStageEl.addEventListener('dragover', onDragOver);
    this.canvasStageEl.addEventListener('dragleave', onDragLeave);
    this.canvasStageEl.addEventListener('drop', onDrop);
    this._disposers.push(() => {
      this.canvasStageEl.removeEventListener('dragenter', onDragEnter);
      this.canvasStageEl.removeEventListener('dragover', onDragOver);
      this.canvasStageEl.removeEventListener('dragleave', onDragLeave);
      this.canvasStageEl.removeEventListener('drop', onDrop);
    });

    // Live reload-free bilingual updates across all 4 tabs, topbar, replay capsule, modal & adapter
    const unsubLocale = onLocaleChange((locale) => {
      this._updateDocumentTitle();
      applyI18nToDom(this.shellEl);
      applyI18nToDom(this.settingsModal.root);
      this.topbar.refreshLocale();
      this.overlays.refreshLocale();
      this.replayEngine.refreshLocale();
      this.chatPanel.refreshLocale();
      this.versionPanel.refreshLocale();
      this.skillsPanel.refreshLocale();
      this.cursorsPanel.refreshLocale();
      this.settingsModal.refreshLocale();
      this.adapter.onLocaleChange(locale);
      this.events.emit('locale:change', { locale });
    });
    this._disposers.push(unsubLocale);
  }

  _updateDocumentTitle() {
    if (typeof document !== 'undefined') {
      document.title = t('site.title.product', { productName: this.adapter.getProductName() });
    }
  }

  async _bootstrapData() {
    await Promise.allSettled([
      this.apiClient.setActiveKinds(this.workspaceId, [this.adapter.kind]),
      this.refreshDocumentCatalog(),
      this.refreshTimeline(),
      this.refreshSkills(),
      this.refreshApprovals(),
      this._loadInitialCursors()
    ]);
  }

  async _loadInitialCursors() {
    try {
      const data = await this.apiClient.listCursors(this.workspaceId);
      this.replayEngine.syncCursors(data?.cursors ?? []);
    } catch { /* ignore when offline */ }
  }

  async refreshDocumentCatalog() {
    try {
      const data = await this.apiClient.listDocuments();
      const sameKind = (data?.documents ?? []).filter((d) => d.kind === this.adapter.kind);
      const seen = new Set();
      const combined = [];
      for (const d of [
        ...sameKind,
        {
          documentId: this.documentId,
          kind: this.adapter.kind,
          displayName: this.documentId === this.adapter.defaultDocId
            ? this.adapter.getDefaultDocLabel()
            : this.documentId
        }
      ]) {
        if (seen.has(d.documentId)) continue;
        seen.add(d.documentId);
        combined.push(d);
      }
      this.topbar.setDocuments(combined, this.documentId);
      this.chatPanel.setDocumentContext(this.topbar.getActiveDocumentLabel());
    } catch {
      this.topbar.setDocuments([{
        documentId: this.documentId,
        kind: this.adapter.kind,
        displayName: this.adapter.getDefaultDocLabel()
      }], this.documentId);
      this.chatPanel.setDocumentContext(this.topbar.getActiveDocumentLabel());
    }
  }

  async refreshTimeline() {
    const seq = ++this._timelineSeq;
    try {
      const graph = await this.apiClient.getGitGraph({
        workspaceId: this.workspaceId,
        documentId: this.documentId,
        limit: 60
      });
      if (seq !== this._timelineSeq) return null;
      this.versionPanel.setGraph(graph, this.branchId);
      return graph;
    } catch {
      return null;
    }
  }

  async refreshSkills() {
    return this.skillsPanel.loadSkills();
  }

  async refreshApprovals() {
    try {
      const data = await this.apiClient.listApprovals(this.workspaceId, 'pending');
      const tickets = data?.tickets ?? [];
      this.overlays.setApprovals(tickets);
      this.chatPanel.setApprovals(tickets);
    } catch { /* ignore */ }
  }

  async _decideApproval(approvalId, approve, inlineMsg = null) {
    if (inlineMsg) {
      inlineMsg.approvalResolved = true;
      this.chatPanel.renderMessages();
    }
    try {
      await this.apiClient.decideApproval(
        approvalId,
        approve,
        approve ? t('chat.approvalApprovedNote') : t('chat.approvalRejectedNote')
      );
      await this.refreshApprovals();
    } catch (err) {
      this.settingsModal.appendTrace('approval.decide.err', String(err));
    }

    if (inlineMsg && !approve) {
      this.chatPanel.messages.push({ role: 'assistant', content: t('chat.cancelled') });
      this.chatPanel.renderMessages();
    }
  }

  async _handleChatSend(text, activeSkill) {
    const cfg = loadModelConfig();
    if (!cfg.baseUrl || !cfg.model) {
      // Allow mock/custom API clients without requiring localStorage model config
      if (!this.apiClient.allowAnonymousChat) {
        this.settingsModal.open(t('chat.noModelHint'));
        return;
      }
    }

    this.chatPanel.messages.push({ role: 'user', content: text });
    const streamMsg = {
      role: 'assistant',
      content: '',
      steps: [],
      isStreaming: true,
      thinkingText: t('chat.thinking')
    };
    this.chatPanel.messages.push(streamMsg);
    const thinkingIdx = this.chatPanel.messages.length - 1;
    this.chatPanel.setBusy(true);
    this.chatPanel.renderMessages();

    const wireMessages = this.chatPanel.messages
      .slice(0, thinkingIdx)
      .filter((m) => !m.isError)
      .map((m) => ({ role: m.role, content: m.content }));

    const requestPayload = {
      workspaceId: this.workspaceId,
      branchId: this.branchId,
      documentId: this.documentId,
      activeKinds: [this.adapter.kind],
      activeSkill,
      locale: getLocale(),
      messages: wireMessages,
      modelConfig: cfg
    };

    const syncCanvasMotion = async (evt) => {
      if (!evt) return;
      this.replayEngine.upsertCursor({
        cursorId: evt.cursorId || 'agent:chat',
        agentName: evt.agentName || t('chat.title'),
        anchor: evt.targetAnchor || null,
        sheetName: evt.sheetName || null,
        phase: evt.phase || 'executing',
        statusLabel: evt.friendlyLabel || t('replay.pointerDefault'),
        ttlMs: 12000
      });
      if (evt.targetAnchor) {
        this.adapter.jumpToAnchor?.(evt.targetAnchor, evt);
        this.replayEngine.refreshCursorPositions();
      }
      if (evt.snapshotJson) {
        try {
          await this.adapter.applySnapshot?.(evt.snapshotJson, { focusSheetName: evt.sheetName || null });
        } catch { /* ignore adapter apply error during live stream */ }
      }
    };

    try {
      let data;
      if (typeof this.apiClient.sendChatStream === 'function') {
        data = await this.apiClient.sendChatStream(requestPayload, {
          onThinking: (evt) => {
            streamMsg.thinkingText = evt.message || t('chat.streamingThinking');
            this.chatPanel.renderMessages();
          },
          onTextDelta: (evt) => {
            if (typeof evt.delta === 'string') {
              streamMsg.content += evt.delta;
              streamMsg.thinkingText = '';
              this.chatPanel.renderMessages();
            }
          },
          onToolStart: (evt) => {
            streamMsg.thinkingText = evt.friendlyLabel || t('chat.stepRunning');
            streamMsg.steps.push({
              callId: evt.callId || null,
              toolName: evt.toolName,
              friendlyLabel: evt.friendlyLabel,
              argsSummary: evt.argsSummary || null,
              status: 'running',
              targetAnchor: evt.targetAnchor || null,
              phase: evt.phase || 'executing',
              sheetName: evt.sheetName || null
            });
            this.chatPanel.renderMessages();
          },
          onToolComplete: (evt) => {
            const matchIdx = evt.callId
              ? streamMsg.steps.findIndex((s) => s.callId === evt.callId)
              : streamMsg.steps.findIndex((s) => s.toolName === evt.toolName && s.status === 'running');
            const updatedStep = {
              callId: evt.callId || null,
              toolName: evt.toolName,
              friendlyLabel: evt.friendlyLabel,
              status: evt.status || 'done',
              summary: evt.summary ?? null,
              targetAnchor: evt.targetAnchor ?? null,
              phase: evt.phase ?? null,
              commitId: evt.commitId ?? null,
              sheetName: evt.sheetName ?? null,
              snapshotJson: evt.snapshotJson ?? null
            };
            if (matchIdx >= 0) {
              streamMsg.steps[matchIdx] = { ...streamMsg.steps[matchIdx], ...updatedStep };
            } else {
              streamMsg.steps.push(updatedStep);
            }
            this.chatPanel.renderMessages();
          },
          onCanvasMotion: (evt) => {
            void syncCanvasMotion(evt);
          },
          onApprovalRequired: (evt) => {
            streamMsg.pendingApproval = evt.pendingApproval ?? null;
            this.chatPanel.renderMessages();
          }
        });
      } else {
        data = await this.apiClient.sendChat(requestPayload);
      }

      const steps = Array.isArray(data?.steps) && data.steps.length > 0 ? data.steps : streamMsg.steps;
      const beforeCommitId = data?.beforeCommitId ?? null;
      const replayTitle = `${t('topbar.replay')}: ${text.slice(0, 20)}${text.length > 20 ? '…' : ''}`;
      if (steps.length > 0) {
        this._lastReplaySession = { title: replayTitle, beforeCommitId, steps };
      }

      this.chatPanel.messages[thinkingIdx] = {
        role: 'assistant',
        content: data?.reply || streamMsg.content || t('chat.completed'),
        steps,
        beforeCommitId,
        replayTitle,
        pendingApproval: data?.pendingApproval ?? streamMsg.pendingApproval ?? null,
        isStreaming: false
      };

      await this.adapter.onAfterChatTurn?.(data);
      await this.refreshTimeline();
      await this.refreshApprovals();
    } catch (err) {
      this.chatPanel.messages[thinkingIdx] = {
        role: 'assistant',
        content: t('chat.networkError', { message: err instanceof Error ? err.message : String(err) }),
        steps: streamMsg.steps,
        isError: true,
        isStreaming: false
      };
    } finally {
      this.chatPanel.setBusy(false);
      this.chatPanel.renderMessages();
    }
  }

  async playRealSessionReplay({ title, beforeCommitId, steps }) {
    if (!Array.isArray(steps) || steps.length === 0) return;
    const finalSnapshot = this.adapter.getSnapshot?.() ?? null;
    const lastStepCommitId = [...steps].reverse().find((s) => s.commitId)?.commitId ?? null;

    await this.replayEngine.play(steps, {
      title,
      onStart: async () => {
        if (beforeCommitId) {
          try {
            const snap = await this.apiClient.getGitSnapshot({ workspaceId: this.workspaceId, commitId: beforeCommitId });
            if (snap?.snapshotJson) await this.adapter.applySnapshot(snap.snapshotJson);
          } catch { /* ignore */ }
        }
      },
      onStep: async (step) => {
        if (step.snapshotJson) {
          await this.adapter.applySnapshot(step.snapshotJson, { focusSheetName: step.sheetName || null });
          return;
        }
        if (step.commitId) {
          try {
            const snap = await this.apiClient.getGitSnapshot({ workspaceId: this.workspaceId, commitId: step.commitId });
            if (snap?.snapshotJson) {
              await this.adapter.applySnapshot(snap.snapshotJson, { focusSheetName: step.sheetName || null });
            }
          } catch { /* ignore */ }
        }
      },
      onEnd: async () => {
        if (finalSnapshot) {
          await this.adapter.applySnapshot(finalSnapshot);
        } else if (lastStepCommitId) {
          try {
            const snap = await this.apiClient.getGitSnapshot({ workspaceId: this.workspaceId, commitId: lastStepCommitId });
            if (snap?.snapshotJson) await this.adapter.applySnapshot(snap.snapshotJson);
          } catch { /* ignore */ }
        }
      }
    });
  }

  async _handleTopbarReplay() {
    if (this._lastReplaySession?.steps?.length > 0) {
      await this.playRealSessionReplay(this._lastReplaySession);
    } else {
      await this.replayEngine.play(this.replayEngine.buildDemoFrames(), {
        title: t('replay.demoTitle', { product: this.adapter.getProductName() })
      });
    }
  }

  async _switchDocument(nextDocId) {
    this.documentId = nextDocId;
    await this.adapter.loadDocument(this.documentId, this.branchId);
    this.chatPanel.setDocumentContext(this.topbar.getActiveDocumentLabel());
    await this.refreshTimeline();
  }

  async _switchBranch(nextBranchId) {
    this.branchId = nextBranchId;
    await this.adapter.loadDocument(this.documentId, this.branchId);
    await this.refreshTimeline();
  }

  async _forkBranch(fromCommitId = null) {
    const promptMsg = fromCommitId ? t('history.promptFork') : t('history.promptNewBranch');
    const name = typeof window.prompt === 'function' ? window.prompt(promptMsg) : null;
    if (!name || !name.trim()) return;
    try {
      await this.apiClient.createGitBranch({
        workspaceId: this.workspaceId,
        newBranchId: name.trim(),
        ...(fromCommitId ? { fromCommitId } : { sourceBranchId: this.branchId })
      });
      this.branchId = name.trim();
      await this.adapter.loadDocument(this.documentId, this.branchId);
      await this.refreshTimeline();
    } catch (err) {
      this.overlays.showToast(err instanceof Error ? err.message : t('history.forkFailed'), 'error');
    }
  }

  async _saveCheckpoint() {
    const snapshotJson = this.adapter.getSnapshot?.();
    if (!snapshotJson) {
      this.overlays.showToast(t('history.autoSavedHint'), 'success');
      return;
    }
    const note = typeof window.prompt === 'function'
      ? window.prompt(t('history.promptCheckpoint'), t('history.defaultCheckpoint'))
      : t('history.defaultCheckpoint');
    if (note === null) return;
    try {
      await this.apiClient.createGitCheckpoint({
        workspaceId: this.workspaceId,
        branchId: this.branchId,
        documentId: this.documentId,
        snapshotJson,
        message: note.trim() || t('history.manualLayer'),
        forceKeyframe: true
      });
      await this.refreshTimeline();
    } catch (err) {
      this.overlays.showToast(err instanceof Error ? err.message : String(err), 'error');
    }
  }

  async _compareCommits(baseCommitId, targetCommitId) {
    try {
      return await this.apiClient.getGitDiff({
        workspaceId: this.workspaceId,
        baseCommitId,
        targetCommitId
      });
    } catch {
      return null;
    }
  }

  async _restoreCommit(commit, titleLabel, timeLabel) {
    const confirmed = typeof window.confirm === 'function'
      ? window.confirm(t('history.confirmRestore', { title: titleLabel, time: timeLabel }))
      : true;
    if (!confirmed) return;
    try {
      await this.apiClient.rollbackGit({
        workspaceId: this.workspaceId,
        branchId: this.branchId,
        targetCommitId: commit.commitId
      });
      await this.adapter.loadDocument(this.documentId, this.branchId);
      await this.refreshTimeline();
    } catch (err) {
      this.overlays.showToast(err instanceof Error ? err.message : String(err), 'error');
    }
  }

  async _replayCommit(commit, titleLabel) {
    const frames = [];
    if (commit.parentCommitId) {
      const diff = await this._compareCommits(commit.parentCommitId, commit.commitId);
      for (const op of (diff?.ops ?? []).slice(0, 8)) {
        const desc = describeSemanticDiffOp(op);
        const opWord = op.op === 'add' ? t('history.diffAdd') : op.op === 'remove' ? t('history.diffRemove') : t('history.diffReplace');
        frames.push({
          friendlyLabel: `${opWord} ${desc.target}`,
          phase: 'executing',
          targetAnchor: desc.target
        });
      }
    }
    const toPlay = frames.length > 0 ? frames : this.replayEngine.buildDemoFrames();
    await this.replayEngine.play(toPlay, { title: t('replay.commitTitle', { title: titleLabel }) });
  }

  async _handleFileUpload(file) {
    const ext = `.${(file.name.split('.').pop() || '').toLowerCase()}`;
    const acceptList = (this.adapter.accept || '*').split(',').map((s) => s.trim().toLowerCase());
    if (!acceptList.includes('*') && !acceptList.includes(ext)) {
      this.overlays.showToast(t('import.toast.badType', { accept: this.adapter.accept }), 'warn');
      return;
    }

    const startedAt = performance.now();
    this.topbar.setImportBusy(true);
    this.overlays.setImportLoading({
      visible: true,
      fileName: file.name,
      fileSize: file.size,
      stage: t('import.stage.upload'),
      percent: 15
    });

    try {
      const payload = await this.apiClient.uploadDocument({
        file,
        workspaceId: this.workspaceId,
        branchId: this.branchId,
        onProgress: (ratio) => {
          this.overlays.setImportLoading({
            visible: true,
            fileName: file.name,
            fileSize: file.size,
            stage: ratio < 0.99 ? t('import.stage.upload') : t('import.stage.saving'),
            percent: Math.min(72, Math.round(15 + ratio * 57))
          });
        }
      });

      this.overlays.setImportLoading({
        visible: true,
        fileName: file.name,
        fileSize: file.size,
        stage: t('import.stage.render'),
        percent: 85
      });

      if (payload?.document?.documentId) {
        this.documentId = payload.document.documentId;
      }
      if (payload?.univerSnapshotJson) {
        await this.adapter.applySnapshot(payload.univerSnapshotJson);
      } else {
        await this.adapter.loadDocument(this.documentId, this.branchId);
      }

      await this.refreshDocumentCatalog();
      await this.refreshTimeline();

      const sec = ((performance.now() - startedAt) / 1000).toFixed(2);
      this.overlays.setImportLoading({
        visible: true,
        fileName: file.name,
        fileSize: file.size,
        stage: t('import.stage.done', { sec }),
        percent: 100,
        done: true
      });
      await new Promise((r) => setTimeout(r, 260));
      this.overlays.setImportLoading({ visible: false });
      this.overlays.showToast(t('import.toast.done', { name: file.name, sec }), 'success');
    } catch (err) {
      this.overlays.setImportLoading({ visible: false });
      this.overlays.showToast(err instanceof Error ? err.message : t('import.toast.failed'), 'error');
    } finally {
      this.topbar.setImportBusy(false);
    }
  }

  async _handleExport() {
    if (typeof this.adapter.exportDocument === 'function') {
      await this.adapter.exportDocument(this.documentId);
      return;
    }
    this.overlays.showToast(`${this.adapter.getExportLabel()}: ${this.documentId}`, 'success');
  }

  async _runMultiCursorDemo() {
    this.replayEngine.setOverlayVisible(true);
    await this.replayEngine.playMultiCursorDemo(async (round) => {
      try {
        await this.apiClient.upsertCursors(this.workspaceId, round.map((c) => ({
          cursorId: c.cursorId,
          documentId: this.documentId,
          agentName: c.agentName,
          color: c.color,
          sheetName: c.sheetName,
          anchor: c.anchor,
          phase: c.phase,
          statusLabel: c.statusLabel,
          ttlMs: 20000
        })));
      } catch { /* fallback to local overlay */ }
    });
  }

  async _clearAllCursors() {
    this.replayEngine.clearAllCursors();
    try {
      await this.apiClient.clearCursors(this.workspaceId);
    } catch { /* ignore */ }
  }

  async _saveCheckpointDirect(message, silent = false) {
    const snapshotJson = this.adapter.getSnapshot?.();
    if (!snapshotJson) return;
    try {
      await this.apiClient.createGitCheckpoint({
        workspaceId: this.workspaceId,
        branchId: this.branchId,
        documentId: this.documentId,
        snapshotJson,
        message: message || t('history.manualLayer'),
        forceKeyframe: true
      });
      await this.refreshTimeline();
    } catch (err) {
      if (!silent) this.overlays.showToast(err instanceof Error ? err.message : String(err), 'error');
    }
  }

  async _handleRealtimeMessage(msg) {
    const method = msg?.method || msg?.type || msg?.event;
    const payload = msg?.params ?? msg?.payload ?? msg;
    const rpcId = msg?.id;

    if (method === 'cursor_update' || method === 'cursor.update') {
      this.replayEngine.upsertCursor(payload);
      return;
    }
    if (method === 'agent_cursor') {
      this.replayEngine.animateLivePointer(payload);
      return;
    }
    if (method === 'canvas_cursors_sync' || method === 'cursors_sync' || method === 'cursors.sync') {
      this.replayEngine.syncCursors(payload?.cursors ?? msg?.cursors ?? []);
      return;
    }
    if (method === 'approval_requested' || method === 'approval.requested') {
      await this.refreshApprovals();
      return;
    }
    if (method === 'snapshot_committed' || method === 'git.committed') {
      await this.refreshTimeline();
      return;
    }

    if (rpcId !== undefined && rpcId !== null) {
      try {
        const result = await this.adapter.onRealtimeMessage(msg, {
          sendWs: (p) => this.realtime?.send(p)
        });
        if (result !== undefined) {
          this.realtime?.send({ jsonrpc: '2.0', id: rpcId, result });
        }
      } catch (err) {
        const message = err instanceof Error ? err.message : String(err);
        this.realtime?.send({ jsonrpc: '2.0', id: rpcId, error: { code: -32000, message } });
        this.settingsModal.appendTrace(`rpc.err:${method}`, { error: message });
      }
      return;
    }

    await this.adapter.onRealtimeMessage(msg, {
      sendWs: (p) => this.realtime?.send(p)
    });
  }

  // ── Public Facade Methods ──
  setDocumentId(docId) {
    if (!docId || docId === this.documentId) return;
    this.documentId = docId;
    void this.refreshDocumentCatalog();
  }

  dispatchAiPrompt(promptText) {
    this.rightPanel.selectTab('assistant');
    this.chatPanel.dispatchPrompt(promptText);
  }
  selectTab(tabId) {
    this.rightPanel.selectTab(tabId);
  }

  togglePanel(forceOpen) {
    if (typeof forceOpen === 'boolean') this.rightPanel.setOpen(forceOpen);
    else this.rightPanel.toggleOpen();
  }

  showToast(message, tone = 'success') {
    this.overlays.showToast(message, tone);
  }

  dispose() {
    for (const fn of this._disposers) fn();
    this._disposers = [];
    this.realtime?.disconnect();
    this.adapter.unmount?.();
    this.replayEngine.dispose();
    this.overlays.dispose();
    this.settingsModal.dispose();
    this.events.clear();
    clear(this.container);
  }
}

/**
 * Convenience entry point for product hosts to mount the unified StudioShell.
 * @param {object} options
 * @returns {StudioShell}
 */
export function mountStudioShell(options) {
  return new StudioShell(options);
}
