import React, { useEffect, useRef, useState } from 'react'
import { AnimatePresence, LayoutGroup, motion } from 'motion/react'
import { CheckCircle2, Cloud, FolderPlus, Info, X } from 'lucide-react'
import { sendCmd, sendDropFiles, useAppState } from './bridge'
import { usePanelDimensions } from './panelLayout'
import { PanelResizeHandle } from './components/UiPrimitives'
import { applyCustomPaletteCssVars } from './paletteUtils'
import { ModalsHost } from './components/Modals'
import {
  AntigravityBottomDock,
  ClaudeBottomPromptBar,
  CodexSidebar,
  TitleBar,
  type ShellChromeProps,
} from './components/TitleBar'
import { WorkspacePage } from './pages/WorkspacePage'
import { ShowcasePage } from './pages/ShowcasePage'
import { SettingsPage } from './pages/SettingsPage'

export function App() {
  const state = useAppState()
  const [draggingOver, setDraggingOver] = useState(false)
  const [projectHubTab, setProjectHubTab] = useState<'save' | 'load' | null>(null)
  const [eyeLibraryOpen, setEyeLibraryOpen] = useState(false)
  const [exportToast, setExportToast] = useState<{ seq: number; text: string; path?: string | null } | null>(null)
  const lastSeenToastSeqRef = useRef<number>(0)
  const { dims, bottomScale, setPanelDimensions, resetPanelDimension } = usePanelDimensions()

  const toastSeq = state?.workspace.exportToastSeq ?? 0
  const toastMessage = state?.workspace.exportToastMessage ?? ''
  const toastFilePath = state?.workspace.exportToastFilePath ?? null

  useEffect(() => {
    if (toastSeq <= 0 || toastSeq === lastSeenToastSeqRef.current) return
    lastSeenToastSeqRef.current = toastSeq
    if (!toastMessage) return
    setExportToast({ seq: toastSeq, text: toastMessage, path: toastFilePath })
    const timer = window.setTimeout(() => {
      setExportToast((cur) => (cur && cur.seq === toastSeq ? null : cur))
    }, 3400)
    return () => window.clearTimeout(timer)
  }, [toastSeq, toastMessage, toastFilePath])

  const openProjectHub = (tab: 'save' | 'load') => {
    setProjectHubTab(tab)
    if (tab === 'load') sendCmd('refreshSavedProjects')
  }

  const openEyeLibrary = () => {
    sendCmd('refreshEyeLibrary')
    setEyeLibraryOpen(true)
  }

  // Synchronize HTML dataset attributes & Custom Color Palette overrides across all 4 UI styles + Light/Dark
  useEffect(() => {
    if (!state) return
    const root = document.documentElement
    root.dataset.uiStyle = state.uiStyle
    root.dataset.colorMode = state.effectiveDark ? 'dark' : 'light'
    root.dataset.density = state.layoutDensity
    applyCustomPaletteCssVars(
      root,
      state.customPaletteEnabled,
      state.activeCustomPalette,
      state.effectiveDark,
      state.uiStyle
    )
  }, [
    state?.uiStyle,
    state?.effectiveDark,
    state?.layoutDensity,
    state?.customPaletteEnabled,
    state?.activeCustomPalette,
  ])

  // Global keyboard shortcuts matching desktop menu bindings
  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      const target = e.target as HTMLElement | null
      const isTextInput =
        target &&
        (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA' || target.isContentEditable)

      if (e.key === 'F5') {
        e.preventDefault()
        sendCmd('relayout')
        return
      }
      if (!e.ctrlKey) return
      switch (e.key.toLowerCase()) {
        case 'o':
          e.preventDefault()
          if (e.shiftKey) openProjectHub('load')
          else sendCmd('openImportPicker')
          break
        case 's':
          e.preventDefault()
          if (e.shiftKey) sendCmd('exportProjectBundle')
          else {
            sendCmd('saveProject')
            setProjectHubTab('save')
          }
          break
        case 'e':
          e.preventDefault()
          sendCmd('exportPrintPdf')
          break
        case 'p':
          e.preventDefault()
          sendCmd('triggerSystemPrint')
          break
        case 'z':
          if (!isTextInput) {
            e.preventDefault()
            sendCmd('undo')
          }
          break
        case 'y':
          if (!isTextInput) {
            e.preventDefault()
            sendCmd('redo')
          }
          break
      }
    }
    window.addEventListener('keydown', onKeyDown)
    return () => window.removeEventListener('keydown', onKeyDown)
  }, [])

  if (!state) {
    return (
      <div className="flex h-screen w-screen flex-col items-center justify-center gap-3 bg-[#0e1220] text-slate-200">
        <img src="/api/app-icon" alt="LumiIris" className="h-12 w-12 animate-pulse rounded-2xl" />
        <div className="text-sm font-medium tracking-wide">正在加载 璃瞳 · LumiIris Studio...</div>
      </div>
    )
  }

  const isAntigravity = state.uiStyle === 'ANTIGRAVITY'
  const isClaude = state.uiStyle === 'CLAUDE_CODE'
  const isCodex = state.uiStyle === 'CODEX'
  const isMaximized = state.isMaximized
  const uiStyleLabel = state.catalog.uiStyles.find((s) => s.value === state.uiStyle)?.label ?? state.uiStyle

  const chromeProps: ShellChromeProps = {
    navIndex: state.navIndex,
    uiStyle: state.uiStyle,
    colorMode: state.colorMode,
    effectiveDark: state.effectiveDark,
    isMaximized: state.isMaximized,
    hasAssets: state.workspace.hasAssets,
    versionName: state.settings.currentVersionName,
    statusMessage: state.workspace.statusMessage,
    assetCount: state.workspace.assets.length,
    cloudDriveTip: state.cloudDriveTip,
    uiStyleLabel,
    customPaletteEnabled: state.customPaletteEnabled,
    activeCustomPalette: state.activeCustomPalette,
    savedCustomPalettes: state.savedCustomPalettes,
    workspace: state.workspace,
    onOpenProjectHub: openProjectHub,
    onOpenEyeLibrary: openEyeLibrary,
  }

  const resizeEdges: { action: string; className: string }[] = isMaximized
    ? []
    : [
        { action: 'resize-n', className: 'top-0 left-2 right-2 h-1.5 cursor-ns-resize' },
        { action: 'resize-s', className: 'bottom-0 left-2 right-2 h-1.5 cursor-ns-resize' },
        { action: 'resize-w', className: 'top-2 bottom-2 left-0 w-1.5 cursor-ew-resize' },
        { action: 'resize-e', className: 'top-2 bottom-2 right-0 w-1.5 cursor-ew-resize' },
        { action: 'resize-nw', className: 'top-0 left-0 h-2.5 w-2.5 cursor-nwse-resize' },
        { action: 'resize-ne', className: 'top-0 right-0 h-2.5 w-2.5 cursor-nesw-resize' },
        { action: 'resize-sw', className: 'bottom-0 left-0 h-2.5 w-2.5 cursor-nesw-resize' },
        { action: 'resize-se', className: 'bottom-0 right-0 h-2.5 w-2.5 cursor-nwse-resize' },
      ]

  const bannerElement = (
    <AnimatePresence>
      {state.activeBannerNotice && (
        <motion.div
          initial={{ height: 0, opacity: 0 }}
          animate={{ height: 'auto', opacity: 1 }}
          exit={{ height: 0, opacity: 0 }}
          className="flex shrink-0 items-center justify-between gap-3 px-4 py-1.5 text-xs"
          style={{
            background: 'var(--accent-soft)',
            color: 'var(--accent-soft-fg)',
            borderBottom: '1px solid var(--border-subtle)',
          }}
        >
          <div className="flex min-w-0 items-center gap-2">
            <Info className="h-3.5 w-3.5 shrink-0" />
            <span className="font-semibold">{state.activeBannerNotice.title}：</span>
            <span className="truncate">{state.activeBannerNotice.body}</span>
          </div>
          <button
            type="button"
            onClick={() => sendCmd('dismissBannerNotice')}
            className="cursor-pointer rounded p-0.5 hover:bg-black/10"
          >
            <X className="h-3.5 w-3.5" />
          </button>
        </motion.div>
      )}
    </AnimatePresence>
  )

  const pageHost = (
    <main className="relative z-10 min-h-0 min-w-0 flex-1">
      <AnimatePresence mode="wait" initial={false}>
        <motion.div
          key={state.navIndex}
          initial={{ opacity: 0, y: 5 }}
          animate={{ opacity: 1, y: 0 }}
          exit={{ opacity: 0, y: -5 }}
          transition={{ duration: 0.16, ease: 'easeOut' }}
          className="h-full w-full"
        >
          {state.navIndex === 0 && (
            <WorkspacePage
              workspace={state.workspace}
              catalog={state.catalog}
              effectiveDark={state.effectiveDark}
              uiStyle={state.uiStyle}
              onOpenEyeLibrary={openEyeLibrary}
            />
          )}
          {state.navIndex === 1 && (
            <ShowcasePage
              showcase={state.showcase}
              hasAssets={state.workspace.hasAssets}
              colorMode={state.workspace.config.colorMode}
              uiStyle={state.uiStyle}
            />
          )}
          {state.navIndex === 2 && (
            <SettingsPage
              settings={state.settings}
              currentProjectId={state.workspace.currentProjectId}
              uiStyle={state.uiStyle}
              colorMode={state.colorMode}
              effectiveDark={state.effectiveDark}
              layoutDensity={state.layoutDensity}
              customPaletteEnabled={state.customPaletteEnabled}
              activeCustomPalette={state.activeCustomPalette}
              savedCustomPalettes={state.savedCustomPalettes}
              onOpenProjectSave={() => openProjectHub('save')}
            />
          )}
        </motion.div>
      </AnimatePresence>
    </main>
  )

  return (
    <LayoutGroup id="lumi-shell">
      <div
        onDragOver={(e) => {
          e.preventDefault()
          if (!draggingOver) setDraggingOver(true)
        }}
        onDragLeave={(e) => {
          if (e.relatedTarget === null) setDraggingOver(false)
        }}
        onDrop={(e) => {
          e.preventDefault()
          setDraggingOver(false)
          if (e.dataTransfer?.files?.length) {
            sendDropFiles(e.dataTransfer.files)
          }
        }}
        className="relative flex h-screen w-screen flex-col overflow-hidden"
        style={{
          background: 'var(--frame-bg)',
          padding: isMaximized ? '0px' : 'var(--frame-pad)',
          transition: 'background-color 180ms ease',
        }}
      >
        {/* Win32 5px Edge Resize Hotzones */}
        {resizeEdges.map((edge) => (
          <div
            key={edge.action}
            onMouseDown={(e) => {
              if (e.button === 0) sendCmd('windowAction', { action: edge.action })
            }}
            className={`fixed z-50 ${edge.className}`}
          />
        ))}

        {/* Inner Architectural Stage Container */}
        <div
          className={`relative z-10 flex min-h-0 flex-1 overflow-hidden ${
            isCodex ? 'flex-row' : 'flex-col'
          }`}
          style={{
            background: isCodex ? 'var(--sidebar-bg)' : 'var(--stage-bg)',
            border: isClaude
              ? '1px solid var(--stage-border)'
              : isCodex || isAntigravity
              ? 'none'
              : '1px solid var(--border-subtle)',
            borderRadius: isMaximized ? '0px' : 'var(--stage-radius)',
            boxShadow: isMaximized ? 'none' : 'var(--stage-shadow)',
            transition: 'background-color 180ms ease, border-color 180ms ease',
          }}
        >
          {isCodex ? (
            <>
              <CodexSidebar {...chromeProps} />
              <PanelResizeHandle
                orientation="vertical"
                onResizeDelta={(dx) => setPanelDimensions({ leftWidth: dims.leftWidth + dx })}
                onReset={() => resetPanelDimension('leftWidth')}
                title="拖动调整左侧栏宽度与字号（双击恢复默认）"
              />
              <div
                className="flex min-h-0 min-w-0 flex-1 flex-col"
                style={{ background: 'var(--stage-bg)' }}
              >
                <TitleBar {...chromeProps} />
                <PanelResizeHandle
                  orientation="horizontal"
                  onResizeDelta={(dy) => setPanelDimensions({ topHeight: dims.topHeight + dy })}
                  onReset={() => resetPanelDimension('topHeight')}
                  title="拖动调整顶栏高度与字号（双击恢复默认）"
                />
                {bannerElement}
                {pageHost}
              </div>
            </>
          ) : (
            <>
              <TitleBar {...chromeProps} />
              <PanelResizeHandle
                orientation="horizontal"
                onResizeDelta={(dy) => setPanelDimensions({ topHeight: dims.topHeight + dy })}
                onReset={() => resetPanelDimension('topHeight')}
                title="拖动调整顶栏高度与字号（双击恢复默认）"
              />
              {bannerElement}
              {pageHost}
              <PanelResizeHandle
                orientation="horizontal"
                reverse
                onResizeDelta={(dy) => setPanelDimensions({ bottomHeight: dims.bottomHeight + dy })}
                onReset={() => resetPanelDimension('bottomHeight')}
                title="拖动调整底栏高度与字号（双击恢复默认）"
              />
              {isAntigravity && <AntigravityBottomDock {...chromeProps} />}
              {isClaude && <ClaudeBottomPromptBar {...chromeProps} />}
              {!isAntigravity && !isClaude && (
                <motion.footer
                  data-panel-scale="true"
                  initial={{ opacity: 0 }}
                  animate={{ opacity: 1 }}
                  transition={{ duration: 0.18 }}
                  className="relative z-20 flex shrink-0 items-center justify-between gap-3 px-3.5 text-[11px]"
                  style={{
                    borderTop: '1px solid var(--border-subtle)',
                    background: 'var(--sidebar-bg)',
                    color: 'var(--text-muted)',
                    height: `${dims.bottomHeight}px`,
                    ['--p-scale' as string]: bottomScale.toFixed(3),
                  }}
                >
                  <div className="flex min-w-0 items-center gap-2 truncate">
                    <span className="font-medium" style={{ color: 'var(--text-secondary)' }}>
                      {uiStyleLabel}
                    </span>
                    <span>·</span>
                    <span className="truncate">{state.workspace.statusMessage}</span>
                  </div>
                  <div className="flex shrink-0 items-center gap-2.5">
                    <span className="hidden sm:inline">{state.cloudDriveTip}</span>
                    <button
                      type="button"
                      onClick={() => sendCmd('openCloudDrive')}
                      className="flex cursor-pointer items-center gap-1 rounded px-2 py-0.5 text-[10.5px] font-medium transition-opacity hover:opacity-85"
                      style={{
                        background: 'var(--accent-soft)',
                        color: 'var(--accent-soft-fg)',
                      }}
                    >
                      <Cloud className="h-3 w-3" />
                      <span>一键跳转网盘</span>
                    </button>
                  </div>
                </motion.footer>
              )}
            </>
          )}
        </div>

        {/* Global File Drag-Drop Overlay */}
        <AnimatePresence>
          {draggingOver && (
            <motion.div
              initial={{ opacity: 0 }}
              animate={{ opacity: 1 }}
              exit={{ opacity: 0 }}
              className="pointer-events-none fixed inset-0 z-50 flex items-center justify-center bg-black/40 backdrop-blur-xs"
            >
              <div
                className="flex flex-col items-center gap-2 rounded-2xl border-2 border-dashed px-10 py-8 shadow-2xl"
                style={{
                  background: 'var(--stage-bg)',
                  borderColor: 'var(--accent)',
                  color: 'var(--text-primary)',
                }}
              >
                <FolderPlus className="h-9 w-9" style={{ color: 'var(--accent)' }} />
                <div className="text-sm font-semibold">松开即可导入眼珠图片 / PSD / .lumi 工程</div>
              </div>
            </motion.div>
          )}
        </AnimatePresence>

        {/* Non-blocking Export Success Toast */}
        <AnimatePresence>
          {exportToast && (
            <motion.div
              key={exportToast.seq}
              initial={{ opacity: 0, y: 14, scale: 0.96 }}
              animate={{ opacity: 1, y: 0, scale: 1 }}
              exit={{ opacity: 0, y: 10, scale: 0.96 }}
              transition={{ duration: 0.18 }}
              className="fixed bottom-12 left-1/2 z-50 flex -translate-x-1/2 items-center gap-2 rounded-xl px-3.5 py-2 text-xs shadow-xl"
              style={{
                background: 'var(--surface)',
                color: 'var(--text-primary)',
                border: '1px solid var(--border-strong)',
              }}
            >
              <CheckCircle2 className="h-4 w-4 shrink-0 text-emerald-500" />
              <span className="max-w-[360px] truncate font-semibold">{exportToast.text}</span>
              {exportToast.path && (
                <button
                  type="button"
                  onClick={() => sendCmd('openExportedFile', { path: exportToast.path })}
                  className="cursor-pointer rounded px-1.5 py-0.5 text-[11px] font-medium hover:underline"
                  style={{ color: 'var(--accent)' }}
                >
                  打开
                </button>
              )}
              <button
                type="button"
                onClick={() => setExportToast(null)}
                className="cursor-pointer rounded p-0.5 opacity-60 hover:opacity-100"
              >
                <X className="h-3.5 w-3.5" />
              </button>
            </motion.div>
          )}
        </AnimatePresence>

        {/* Modals Host */}
        <ModalsHost
          modals={state.modals}
          catalog={state.catalog}
          uiStyle={state.uiStyle}
          workspace={state.workspace}
          savedProjects={state.settings.savedProjects}
          projectHubTab={projectHubTab}
          onCloseProjectHub={() => setProjectHubTab(null)}
          onChangeProjectHubTab={openProjectHub}
          eyeLibraryOpen={eyeLibraryOpen}
          onCloseEyeLibrary={() => setEyeLibraryOpen(false)}
        />
      </div>
    </LayoutGroup>
  )
}
