import React from 'react'
import { motion } from 'motion/react'
import {
  Cloud,
  Copy,
  FileText,
  FolderOpen,
  FolderPlus,
  Grid,
  Layers,
  Minus,
  Monitor,
  Moon,
  Palette,
  RefreshCw,
  Save,
  Settings,
  Square,
  Sun,
  X,
} from 'lucide-react'
import { sendCmd } from '../bridge'
import { usePanelDimensions } from '../panelLayout'
import { AssetLibraryContent } from '../pages/WorkspacePage'
import { ColorPalettePopover } from './ColorPalettePopover'
import type {
  CustomThemePalette,
  DesktopUiThemeStyle,
  ThemeColorMode,
  WorkspaceStateDto,
} from '../types'

export const THEME_QUICK_ITEMS: { id: DesktopUiThemeStyle; label: string }[] = [
  { id: 'REUI', label: 'REUI' },
  { id: 'CLAUDE_CODE', label: 'Claude' },
  { id: 'ANTIGRAVITY', label: '反重力' },
  { id: 'CODEX', label: 'Codex' },
]

export const SHELL_MORPH_SPRING = {
  type: 'spring' as const,
  stiffness: 250,
  damping: 30,
  mass: 0.9,
}

export const NAV_TABS = [
  { idx: 0, label: '打印排版', slug: 'print-sheet.lumi', icon: Grid },
  { idx: 1, label: '展示色卡', slug: 'showcase-card.png', icon: Palette },
  { idx: 2, label: '设置', slug: 'studio.config.json', icon: Settings },
]

export interface ShellChromeProps {
  navIndex: number
  uiStyle: DesktopUiThemeStyle
  colorMode: ThemeColorMode
  effectiveDark: boolean
  isMaximized: boolean
  hasAssets: boolean
  versionName: string
  statusMessage: string
  assetCount: number
  cloudDriveTip: string
  uiStyleLabel: string
  customPaletteEnabled: boolean
  activeCustomPalette?: CustomThemePalette | null
  savedCustomPalettes: CustomThemePalette[]
  workspace: WorkspaceStateDto
  onOpenProjectHub: (tab: 'save' | 'load') => void
  onOpenEyeLibrary?: () => void
}

const onDragMouseDown = (e: React.MouseEvent<HTMLElement>) => {
  if (e.button !== 0) return
  const target = e.target as HTMLElement
  if (target.closest('button, input, select, [data-no-drag="true"]')) return
  sendCmd('windowAction', { action: 'drag' })
}

const onDragDoubleClick = (e: React.MouseEvent<HTMLElement>) => {
  const target = e.target as HTMLElement
  if (target.closest('button, input, select, [data-no-drag="true"]')) return
  sendCmd('windowAction', { action: 'toggleMaximize' })
}

function WindowChromeButtons({ isMaximized }: { isMaximized: boolean }) {
  return (
    <div
      className="ml-1 flex shrink-0 items-center gap-0.5 pl-1.5"
      style={{ borderLeft: '1px solid var(--border-subtle)' }}
      data-no-drag="true"
    >
      <button
        type="button"
        title="最小化"
        onClick={() => sendCmd('windowAction', { action: 'minimize' })}
        className="flex h-7 w-7 cursor-pointer items-center justify-center rounded-md transition-colors hover:bg-black/10"
        style={{ color: 'var(--text-secondary)' }}
      >
        <Minus className="h-3.5 w-3.5" />
      </button>
      <button
        type="button"
        title={isMaximized ? '还原窗口' : '最大化'}
        onClick={() => sendCmd('windowAction', { action: 'toggleMaximize' })}
        className="flex h-7 w-7 cursor-pointer items-center justify-center rounded-md transition-colors hover:bg-black/10"
        style={{ color: 'var(--text-secondary)' }}
      >
        {isMaximized ? <Copy className="h-3 w-3" /> : <Square className="h-3 w-3" />}
      </button>
      <button
        type="button"
        title="关闭"
        onClick={() => sendCmd('windowAction', { action: 'close' })}
        className="flex h-7 w-7 cursor-pointer items-center justify-center rounded-md transition-colors hover:bg-red-500 hover:text-white"
        style={{ color: 'var(--text-secondary)' }}
      >
        <X className="h-3.5 w-3.5" />
      </button>
    </div>
  )
}

function ThemeStylePills({
  uiStyle,
  compact = false,
}: {
  uiStyle: DesktopUiThemeStyle
  compact?: boolean
}) {
  const isCodex = uiStyle === 'CODEX'
  const isClaude = uiStyle === 'CLAUDE_CODE'
  const isAntigravity = uiStyle === 'ANTIGRAVITY'
  const containerRadius = compact ? 10 : isCodex ? 9999 : isAntigravity ? 8 : 6
  const pillRadius = isCodex ? 9999 : isAntigravity ? 6 : 4
  return (
    <div
      data-no-drag="true"
      className={`flex items-center gap-0.5 p-0.5 ${compact ? 'grid w-full grid-cols-2 gap-1 p-1' : ''}`}
      style={{
        background: 'var(--surface-muted)',
        border: isCodex ? 'none' : '1px solid var(--border-subtle)',
        borderRadius: containerRadius,
      }}
      title="实时切换 4 套独立架构 UI 主题"
    >
      {THEME_QUICK_ITEMS.map((t) => {
        const active = uiStyle === t.id
        return (
          <button
            key={t.id}
            type="button"
            data-demo={`theme-${t.id}`}
            onClick={() => sendCmd('setUiStyle', { style: t.id })}
            className={`relative cursor-pointer px-2 py-0.5 text-[10.5px] font-medium whitespace-nowrap transition-colors ${
              isClaude ? 'font-mono-num' : ''
            } ${compact ? 'text-center px-1' : ''}`}
            style={{
              color: active ? 'var(--surface-active-fg)' : 'var(--text-muted)',
              borderRadius: pillRadius,
            }}
          >
            {active && (
              <motion.span
                layoutId={`theme-pill-${uiStyle}`}
                transition={{ type: 'spring', stiffness: 380, damping: 32 }}
                className="absolute inset-0"
                style={{
                  background: 'var(--surface-active)',
                  borderRadius: pillRadius,
                }}
              />
            )}
            <span className="relative z-10">{t.label}</span>
          </button>
        )
      })}
    </div>
  )
}

function DarkModeButton({
  uiStyle,
  colorMode,
  effectiveDark,
}: {
  uiStyle: DesktopUiThemeStyle
  colorMode: ThemeColorMode
  effectiveDark: boolean
}) {
  return (
    <button
      type="button"
      data-demo="toggle-dark"
      onClick={() => sendCmd('toggleQuickTheme')}
      title={`切换明暗模式 (当前：${colorMode === 'SYSTEM' ? '跟随系统' : effectiveDark ? '深色' : '浅色'})`}
      className="flex h-7 w-7 shrink-0 cursor-pointer items-center justify-center transition-colors hover:opacity-85"
      style={{
        background: 'var(--surface-muted)',
        border: uiStyle === 'CODEX' ? 'none' : '1px solid var(--border-subtle)',
        borderRadius: uiStyle === 'CODEX' ? 9999 : uiStyle === 'ANTIGRAVITY' ? 8 : 6,
        color: 'var(--text-secondary)',
      }}
    >
      {colorMode === 'SYSTEM' ? (
        <Monitor className="h-3.5 w-3.5" />
      ) : effectiveDark ? (
        <Moon className="h-3.5 w-3.5" />
      ) : (
        <Sun className="h-3.5 w-3.5" />
      )}
    </button>
  )
}

export function TitleBar(props: ShellChromeProps) {
  const {
    navIndex,
    uiStyle,
    colorMode,
    effectiveDark,
    isMaximized,
    hasAssets,
    versionName,
    customPaletteEnabled,
    activeCustomPalette,
    savedCustomPalettes,
    workspace,
    onOpenProjectHub,
  } = props

  const { dims, topScale } = usePanelDimensions()
  const topScaleStyle = { ['--p-scale' as string]: topScale.toFixed(3) }
  const activeTab = NAV_TABS.find((t) => t.idx === navIndex) ?? NAV_TABS[0]

  // -------------------------------------------------------------
  // 4. CODEX SHELL: Minimal Top Stage Header (Right half only)
  // -------------------------------------------------------------
  if (uiStyle === 'CODEX') {
    return (
      <header
        data-panel-scale="true"
        onMouseDown={onDragMouseDown}
        onDoubleClick={onDragDoubleClick}
        className="relative z-20 flex shrink-0 items-center justify-between gap-3 px-4 select-none"
        style={{ background: 'var(--stage-bg)', height: `${dims.topHeight}px`, ...topScaleStyle }}
      >
        <div className="flex min-w-0 items-center gap-2">
          <span className="text-[13px] font-semibold tracking-tight" style={{ color: 'var(--text-primary)' }}>
            {activeTab.label}
          </span>
          <button
            type="button"
            data-no-drag="true"
            title="点击管理 / 重命名 / 导出当前工程"
            onClick={() => onOpenProjectHub('save')}
            className="hidden max-w-[180px] cursor-pointer truncate rounded-full px-2.5 py-0.5 text-[10.5px] font-medium transition-opacity hover:opacity-80 sm:inline-block"
            style={{ background: 'var(--surface-muted)', color: 'var(--text-secondary)' }}
          >
            {workspace.projectName}
          </button>
        </div>

        <div className="flex shrink-0 items-center gap-1.5" data-no-drag="true">
          <div className="flex shrink-0 items-center gap-1.5">
            <button
              type="button"
              onClick={() => onOpenProjectHub('save')}
              title="保存当前工程 / 导出 .lumi 文件 (Ctrl+S)"
              className="flex cursor-pointer items-center gap-1 rounded-full px-2.5 py-1 text-[11px] font-medium transition-colors hover:opacity-85"
              style={{
                background: 'var(--surface-muted)',
                color: 'var(--text-primary)',
              }}
            >
              <Save className="h-3.5 w-3.5" />
              <span className="hidden xl:inline">保存工程</span>
              <span className="xl:hidden">保存</span>
            </button>
            <button
              type="button"
              onClick={() => onOpenProjectHub('load')}
              title="读取历史工程或从电脑打开 .lumi 文件 (Ctrl+Shift+O)"
              className="flex cursor-pointer items-center gap-1 rounded-full px-2.5 py-1 text-[11px] font-medium transition-colors hover:opacity-85"
              style={{
                background: 'var(--surface-muted)',
                color: 'var(--text-primary)',
              }}
            >
              <FolderOpen className="h-3.5 w-3.5" />
              <span className="hidden xl:inline">读取工程</span>
              <span className="xl:hidden">读取</span>
            </button>
          </div>
          <button
            type="button"
            onClick={() => sendCmd('openImportPicker')}
            className="flex cursor-pointer items-center gap-1 rounded-full px-3 py-1 text-[11.5px] font-medium transition-colors hover:opacity-85"
            style={{
              background: 'var(--surface-muted)',
              color: 'var(--text-primary)',
            }}
          >
            <FolderPlus className="h-3.5 w-3.5" />
            <span>导入</span>
          </button>
          <button
            type="button"
            disabled={!hasAssets}
            onClick={() => sendCmd('exportPrintPsd')}
            className="flex cursor-pointer items-center gap-1 rounded-full px-2.5 py-1 text-[11.5px] font-medium transition-opacity hover:opacity-90 disabled:cursor-not-allowed disabled:opacity-40"
            style={{
              background: 'var(--surface-muted)',
              color: 'var(--text-primary)',
            }}
            title={workspace.exportPrintPsdTooltip}
          >
            <Layers className="h-3.5 w-3.5" />
            <span>导出 PSD</span>
          </button>
          <button
            type="button"
            disabled={!hasAssets}
            onClick={() => sendCmd('exportPrintPdf')}
            className="flex cursor-pointer items-center gap-1 rounded-full px-3 py-1 text-[11.5px] font-semibold transition-opacity hover:opacity-90 disabled:cursor-not-allowed disabled:opacity-40"
            style={{
              background: 'var(--accent)',
              color: 'var(--accent-fg)',
            }}
          >
            <FileText className="h-3.5 w-3.5" />
            <span>导出 PDF</span>
          </button>
          <WindowChromeButtons isMaximized={isMaximized} />
        </div>
      </header>
    )
  }

  // -------------------------------------------------------------
  // 2. CLAUDE CODE SHELL: Terminal Breadcrumb + Underlined Tabs
  // -------------------------------------------------------------
  if (uiStyle === 'CLAUDE_CODE') {
    return (
      <header
        data-panel-scale="true"
        onMouseDown={onDragMouseDown}
        onDoubleClick={onDragDoubleClick}
        className="relative z-20 flex shrink-0 items-center justify-between gap-2 px-3.5 select-none"
        style={{
          background: 'var(--sidebar-bg)',
          borderBottom: '1px solid var(--border-subtle)',
          height: `${dims.topHeight}px`,
          ...topScaleStyle,
        }}
      >
        {/* Terminal Breadcrumb + Always-Visible Project Controls Left */}
        <div className="flex min-w-0 items-center gap-1.5">
          <motion.div
            layoutId="shell-brand-badge"
            layout="position"
            transition={SHELL_MORPH_SPRING}
            className="flex shrink-0 items-center gap-1.5"
          >
            <span className="text-sm font-bold leading-none" style={{ color: 'var(--accent)' }}>
              ✻
            </span>
            <span className="font-mono-num text-[11.5px] font-semibold" style={{ color: 'var(--text-primary)' }}>
              ~/lumiiris/
            </span>
          </motion.div>
          <button
            type="button"
            data-no-drag="true"
            onClick={() => onOpenProjectHub('save')}
            title={`当前工程：${workspace.projectName} · 点击保存或导出`}
            className="font-mono-num hidden max-w-[130px] cursor-pointer truncate rounded px-1.5 py-0.5 text-[10.5px] font-medium hover:opacity-85 lg:inline-block"
            style={{
              background: 'var(--accent-soft)',
              color: 'var(--accent-soft-fg)',
            }}
          >
            {workspace.projectName}
          </button>
          <div className="ml-1 flex shrink-0 items-center gap-1" data-no-drag="true">
            <button
              type="button"
              onClick={() => onOpenProjectHub('save')}
              title="保存工程 / 导出 .lumi (Ctrl+S)"
              className="flex cursor-pointer items-center gap-1 rounded px-2 py-0.5 text-[10.5px] font-semibold transition-opacity hover:opacity-85"
              style={{
                background: 'var(--surface)',
                border: '1px solid var(--border-strong)',
                color: 'var(--text-primary)',
              }}
            >
              <Save className="h-3 w-3" style={{ color: 'var(--accent)' }} />
              <span className="hidden xl:inline">保存工程</span>
              <span className="xl:hidden">保存</span>
            </button>
            <button
              type="button"
              onClick={() => onOpenProjectHub('load')}
              title="读取工程 / 打开 .lumi (Ctrl+Shift+O)"
              className="flex cursor-pointer items-center gap-1 rounded px-2 py-0.5 text-[10.5px] font-medium transition-opacity hover:opacity-85"
              style={{
                background: 'var(--surface)',
                border: '1px solid var(--border-subtle)',
                color: 'var(--text-secondary)',
              }}
            >
              <FolderOpen className="h-3 w-3" />
              <span className="hidden xl:inline">读取工程</span>
              <span className="xl:hidden">读取</span>
            </button>
          </div>
        </div>

        {/* Center: Editorial Underlined Tabs */}
        <motion.nav
          layoutId="shell-nav-capsule"
          layout="position"
          transition={SHELL_MORPH_SPRING}
          data-no-drag="true"
          className="relative flex h-full shrink-0 items-end gap-1"
          style={{ willChange: 'transform' }}
        >
          {NAV_TABS.map((tab) => {
            const active = navIndex === tab.idx
            return (
              <button
                key={tab.idx}
                type="button"
                data-demo={`nav-${tab.idx}`}
                onClick={() => sendCmd('switchTab', { index: tab.idx })}
                className="font-mono-num relative flex h-[34px] cursor-pointer items-center gap-1.5 rounded-t-md px-3 text-[11.5px] font-medium whitespace-nowrap transition-colors"
                style={{
                  background: active ? 'var(--stage-bg)' : 'transparent',
                  color: active ? 'var(--text-primary)' : 'var(--text-muted)',
                }}
              >
                <span>{tab.label}</span>
                {active && (
                  <motion.span
                    layoutId={`nav-active-${uiStyle}`}
                    transition={{ type: 'spring', stiffness: 380, damping: 32 }}
                    className="absolute right-0 bottom-0 left-0 h-[2px]"
                    style={{ background: 'var(--accent)' }}
                  />
                )}
              </button>
            )
          })}
        </motion.nav>

        {/* Right: Mono Theme Switcher + Palette + Dark + Chrome */}
        <div className="flex shrink-0 items-center gap-1" data-no-drag="true">
          <motion.div
            layoutId="shell-appearance-capsule"
            layout="position"
            transition={SHELL_MORPH_SPRING}
            className="flex shrink-0 items-center gap-1"
            style={{ willChange: 'transform' }}
          >
            <ThemeStylePills uiStyle={uiStyle} />
            <ColorPalettePopover
              uiStyle={uiStyle}
              effectiveDark={effectiveDark}
              customPaletteEnabled={customPaletteEnabled}
              activeCustomPalette={activeCustomPalette}
              savedCustomPalettes={savedCustomPalettes}
              compactButton
            />
            <DarkModeButton uiStyle={uiStyle} colorMode={colorMode} effectiveDark={effectiveDark} />
          </motion.div>
          <WindowChromeButtons isMaximized={isMaximized} />
        </div>
      </header>
    )
  }

  // -------------------------------------------------------------
  // 3. ANTIGRAVITY SHELL: Clean Flush Top Bar (Nav sits in Bottom Dock)
  // -------------------------------------------------------------
  if (uiStyle === 'ANTIGRAVITY') {
    return (
      <header
        data-panel-scale="true"
        onMouseDown={onDragMouseDown}
        onDoubleClick={onDragDoubleClick}
        className="relative z-20 flex shrink-0 items-center justify-between gap-2 px-3 select-none"
        style={{ background: 'transparent', height: `${dims.topHeight}px`, ...topScaleStyle }}
      >
        <div className="flex min-w-0 items-center gap-2">
          <motion.div
            layoutId="shell-brand-badge"
            layout="position"
            transition={SHELL_MORPH_SPRING}
            className="flex items-center gap-2"
          >
            <img src="/api/app-icon" alt="璃瞳" className="h-5 w-5 shrink-0 rounded-md object-contain" draggable={false} />
            <span className="font-display text-[13px] font-semibold tracking-tight">璃瞳</span>
          </motion.div>
          <button
            type="button"
            data-no-drag="true"
            onClick={() => onOpenProjectHub('save')}
            title={`当前工程：${workspace.projectName}`}
            className="hidden max-w-[160px] cursor-pointer truncate rounded-lg px-2 py-0.5 text-[10.5px] font-medium transition-colors hover:opacity-85 lg:inline-block"
            style={{
              background: 'var(--surface)',
              border: '1px solid var(--border-subtle)',
              color: 'var(--text-secondary)',
            }}
          >
            {workspace.projectName}
          </button>
          <span className="font-mono-num hidden text-[10.5px] 2xl:inline" style={{ color: 'var(--text-muted)' }}>
            v{versionName}
          </span>
        </div>

        <div className="flex shrink-0 items-center gap-1.5" data-no-drag="true">
          <motion.div
            layoutId="shell-appearance-capsule"
            layout="position"
            transition={SHELL_MORPH_SPRING}
            className="flex shrink-0 items-center gap-1.5"
            style={{ willChange: 'transform' }}
          >
            <ThemeStylePills uiStyle={uiStyle} />
            <ColorPalettePopover
              uiStyle={uiStyle}
              effectiveDark={effectiveDark}
              customPaletteEnabled={customPaletteEnabled}
              activeCustomPalette={activeCustomPalette}
              savedCustomPalettes={savedCustomPalettes}
            />
            <DarkModeButton uiStyle={uiStyle} colorMode={colorMode} effectiveDark={effectiveDark} />
          </motion.div>
          <div className="flex shrink-0 items-center gap-1">
            <button
              type="button"
              onClick={() => onOpenProjectHub('save')}
              title="保存当前工程 / 导出 .lumi 文件 (Ctrl+S)"
              className="flex h-7 cursor-pointer items-center gap-1 rounded-lg px-2.5 text-[11px] font-medium transition-colors hover:opacity-85"
              style={{
                background: 'var(--surface)',
                border: '1px solid var(--border-subtle)',
                color: 'var(--text-primary)',
              }}
            >
              <Save className="h-3.5 w-3.5" style={{ color: 'var(--accent)' }} />
              <span className="hidden xl:inline">保存工程</span>
              <span className="xl:hidden">保存</span>
            </button>
            <button
              type="button"
              onClick={() => onOpenProjectHub('load')}
              title="读取历史工程或从电脑打开 .lumi 文件 (Ctrl+Shift+O)"
              className="flex h-7 cursor-pointer items-center gap-1 rounded-lg px-2.5 text-[11px] font-medium transition-colors hover:opacity-85"
              style={{
                background: 'var(--surface)',
                border: '1px solid var(--border-subtle)',
                color: 'var(--text-primary)',
              }}
            >
              <FolderOpen className="h-3.5 w-3.5" />
              <span className="hidden xl:inline">读取工程</span>
              <span className="xl:hidden">读取</span>
            </button>
          </div>
          <button
            type="button"
            onClick={() => sendCmd('openImportPicker')}
            className="flex h-7 cursor-pointer items-center gap-1 rounded-lg px-2.5 text-[11px] font-medium transition-colors hover:opacity-85"
            style={{
              background: 'var(--surface)',
              border: '1px solid var(--border-subtle)',
              color: 'var(--text-primary)',
            }}
          >
            <FolderPlus className="h-3.5 w-3.5" />
            <span>导入</span>
          </button>
          <button
            type="button"
            disabled={!hasAssets}
            onClick={() => sendCmd('exportPrintPsd')}
            className="flex h-7 cursor-pointer items-center gap-1 rounded-lg px-2.5 text-[11px] font-medium transition-colors hover:opacity-85 disabled:cursor-not-allowed disabled:opacity-40"
            style={{
              background: 'var(--surface)',
              border: '1px solid var(--border-subtle)',
              color: 'var(--text-primary)',
            }}
            title={workspace.exportPrintPsdTooltip}
          >
            <Layers className="h-3.5 w-3.5" />
            <span>导出 PSD</span>
          </button>
          <button
            type="button"
            disabled={!hasAssets}
            onClick={() => sendCmd('exportPrintPdf')}
            className="flex h-7 cursor-pointer items-center gap-1 rounded-lg px-3 text-[11px] font-semibold transition-opacity hover:opacity-90 disabled:cursor-not-allowed disabled:opacity-40"
            style={{
              background: 'var(--accent)',
              color: 'var(--accent-fg)',
            }}
          >
            <FileText className="h-3.5 w-3.5" />
            <span>导出 PDF</span>
          </button>
          <WindowChromeButtons isMaximized={isMaximized} />
        </div>
      </header>
    )
  }

  // -------------------------------------------------------------
  // 1. REUI SHELL: Structured 1px-Bordered Engineering Command Header
  // -------------------------------------------------------------
  return (
    <header
      data-panel-scale="true"
      onMouseDown={onDragMouseDown}
      onDoubleClick={onDragDoubleClick}
      className="relative z-20 flex shrink-0 items-center justify-between gap-2 px-3.5 select-none"
      style={{
        background: 'var(--stage-bg)',
        borderBottom: '1px solid var(--border-subtle)',
        height: `${dims.topHeight}px`,
        ...topScaleStyle,
      }}
    >
      <div className="flex min-w-0 items-center gap-2">
        <motion.div
          layoutId="shell-brand-badge"
          layout="position"
          transition={SHELL_MORPH_SPRING}
          className="flex min-w-0 items-center gap-2"
        >
          <img src="/api/app-icon" alt="璃瞳" className="h-5 w-5 shrink-0 rounded object-contain" draggable={false} />
          <span className="font-display truncate text-[13px] font-semibold tracking-tight">
            璃瞳 · LumiIris
          </span>
        </motion.div>
        <button
          type="button"
          data-no-drag="true"
          onClick={() => onOpenProjectHub('save')}
          title={`当前工程：${workspace.projectName}`}
          className="font-mono-num hidden max-w-[125px] cursor-pointer truncate rounded px-1.5 py-0.5 text-[10px] font-medium hover:opacity-85 2xl:inline-block"
          style={{
            background: 'var(--surface-muted)',
            border: '1px solid var(--border-subtle)',
            color: 'var(--text-secondary)',
          }}
        >
          {workspace.projectName}
        </button>
        <span
          className="font-mono-num hidden rounded px-1.5 py-0.5 text-[10px] font-medium xl:inline-block"
          style={{
            background: 'var(--surface-muted)',
            border: '1px solid var(--border-subtle)',
            color: 'var(--text-muted)',
          }}
        >
          v{versionName}
        </span>
      </div>

      {/* Center: Squared ReUI Segmented Bar */}
      <motion.nav
        layoutId="shell-nav-capsule"
        layout="position"
        transition={SHELL_MORPH_SPRING}
        data-no-drag="true"
        className="relative flex shrink-0 items-center gap-0.5 p-0.5"
        style={{
          background: 'var(--surface-muted)',
          border: '1px solid var(--border-subtle)',
          borderRadius: 6,
          willChange: 'transform',
        }}
      >
        {NAV_TABS.map((tab) => {
          const active = navIndex === tab.idx
          const Icon = tab.icon
          return (
            <button
              key={tab.idx}
              type="button"
              data-demo={`nav-${tab.idx}`}
              onClick={() => sendCmd('switchTab', { index: tab.idx })}
              className="relative flex cursor-pointer items-center gap-1 rounded px-2.5 py-1 text-[11.5px] font-medium whitespace-nowrap transition-colors"
              style={{
                color: active ? 'var(--surface-active-fg)' : 'var(--text-secondary)',
              }}
            >
              {active && (
                <motion.span
                  layoutId={`nav-active-${uiStyle}`}
                  transition={{ type: 'spring', stiffness: 380, damping: 32 }}
                  className="absolute inset-0 rounded shadow-xs"
                  style={{ background: 'var(--surface-active)' }}
                />
              )}
              <Icon className="relative z-10 h-3.5 w-3.5" />
              <span className="relative z-10">{tab.label}</span>
            </button>
          )
        })}
      </motion.nav>

      {/* Right: Theme + Palette + Save/Load Project + Quick Export + Chrome */}
      <div className="flex shrink-0 items-center gap-1" data-no-drag="true">
        <motion.div
          layoutId="shell-appearance-capsule"
          layout="position"
          transition={SHELL_MORPH_SPRING}
          className="flex shrink-0 items-center gap-1"
          style={{ willChange: 'transform' }}
        >
          <ThemeStylePills uiStyle={uiStyle} />
          <ColorPalettePopover
            uiStyle={uiStyle}
            effectiveDark={effectiveDark}
            customPaletteEnabled={customPaletteEnabled}
            activeCustomPalette={activeCustomPalette}
            savedCustomPalettes={savedCustomPalettes}
            compactButton
          />
          <DarkModeButton uiStyle={uiStyle} colorMode={colorMode} effectiveDark={effectiveDark} />
        </motion.div>
        <div className="flex shrink-0 items-center gap-1">
          <button
            type="button"
            onClick={() => onOpenProjectHub('save')}
            title="保存当前工程 / 导出 .lumi 文件 (Ctrl+S)"
            className="flex h-7 cursor-pointer items-center gap-1 rounded-md px-2 text-[11px] font-semibold transition-opacity hover:opacity-90"
            style={{
              background: 'var(--surface)',
              border: '1px solid var(--border-strong)',
              color: 'var(--text-primary)',
            }}
          >
            <Save className="h-3.5 w-3.5" style={{ color: 'var(--accent)' }} />
            <span className="hidden xl:inline">保存工程</span>
            <span className="xl:hidden">保存</span>
          </button>
          <button
            type="button"
            onClick={() => onOpenProjectHub('load')}
            title="读取历史工程或从电脑打开 .lumi 文件 (Ctrl+Shift+O)"
            className="flex h-7 cursor-pointer items-center gap-1 rounded-md px-2 text-[11px] font-medium transition-opacity hover:opacity-90"
            style={{
              background: 'var(--surface)',
              border: '1px solid var(--border-subtle)',
              color: 'var(--text-primary)',
            }}
          >
            <FolderOpen className="h-3.5 w-3.5" />
            <span className="hidden xl:inline">读取工程</span>
            <span className="xl:hidden">读取</span>
          </button>
        </div>
        <button
          type="button"
          onClick={() => sendCmd('openImportPicker')}
          className="flex h-7 cursor-pointer items-center gap-1 rounded-md px-2.5 text-[11px] font-medium transition-opacity hover:opacity-90"
          style={{
            background: 'var(--surface)',
            border: '1px solid var(--border-subtle)',
            color: 'var(--text-primary)',
          }}
        >
          <FolderPlus className="h-3.5 w-3.5" />
          <span>导入</span>
        </button>
        <button
          type="button"
          disabled={!hasAssets}
          onClick={() => sendCmd('exportPrintPsd')}
          className="flex h-7 cursor-pointer items-center gap-1 rounded-md px-2 text-[11px] font-medium transition-opacity hover:opacity-90 disabled:cursor-not-allowed disabled:opacity-40"
          style={{
            background: 'var(--surface)',
            border: '1px solid var(--border-subtle)',
            color: 'var(--text-primary)',
          }}
          title={workspace.exportPrintPsdTooltip}
        >
          <Layers className="h-3.5 w-3.5" />
          <span>导出 PSD</span>
        </button>
        <button
          type="button"
          disabled={!hasAssets}
          onClick={() => sendCmd('exportPrintPdf')}
          className="flex h-7 cursor-pointer items-center gap-1 rounded-md px-2.5 text-[11px] font-semibold transition-opacity hover:opacity-90 disabled:cursor-not-allowed disabled:opacity-40"
          style={{
            background: 'var(--accent)',
            color: 'var(--accent-fg)',
          }}
        >
          <FileText className="h-3.5 w-3.5" />
          <span>导出 PDF</span>
        </button>
        <WindowChromeButtons isMaximized={isMaximized} />
      </div>
    </header>
  )
}

export function CodexSidebar(props: ShellChromeProps) {
  const {
    navIndex,
    uiStyle,
    colorMode,
    effectiveDark,
    versionName,
    statusMessage,
    cloudDriveTip,
    customPaletteEnabled,
    activeCustomPalette,
    savedCustomPalettes,
    workspace,
  } = props

  const { dims, leftScale } = usePanelDimensions()

  return (
    <aside
      data-panel-scale="true"
      className="relative z-20 flex h-full min-h-0 shrink-0 flex-col p-3 select-none"
      style={{
        background: 'var(--sidebar-bg)',
        width: `${dims.leftWidth}px`,
        ['--p-scale' as string]: leftScale.toFixed(3),
      }}
    >
      <div className="shrink-0 space-y-2.5">
        {/* Draggable Brand Identity */}
        <div
          onMouseDown={onDragMouseDown}
          onDoubleClick={onDragDoubleClick}
          className="flex cursor-default items-center justify-between gap-2 px-1 py-0.5"
        >
          <motion.div
            layoutId="shell-brand-badge"
            layout="position"
            transition={SHELL_MORPH_SPRING}
            className="flex min-w-0 items-center gap-2"
          >
            <img src="/api/app-icon" alt="璃瞳" className="h-5 w-5 rounded-md object-contain" draggable={false} />
            <span className="truncate text-[13px] font-semibold tracking-tight" style={{ color: 'var(--text-primary)' }}>
              璃瞳
            </span>
          </motion.div>
          <span className="font-mono-num shrink-0 text-[10px]" style={{ color: 'var(--text-muted)' }}>
            v{versionName}
          </span>
        </div>

        {/* Vertical Navigation Stack */}
        <motion.nav
          layoutId="shell-nav-capsule"
          layout="position"
          transition={SHELL_MORPH_SPRING}
          className="space-y-0.5"
          style={{ willChange: 'transform' }}
        >
          {NAV_TABS.map((tab) => {
            const active = navIndex === tab.idx
            const Icon = tab.icon
            return (
              <button
                key={tab.idx}
                type="button"
                data-demo={`nav-${tab.idx}`}
                onClick={() => sendCmd('switchTab', { index: tab.idx })}
                className="relative flex w-full cursor-pointer items-center gap-2.5 rounded-xl px-2.5 py-1.5 text-left text-[12px] font-medium transition-colors"
                style={{
                  color: active ? 'var(--text-primary)' : 'var(--text-secondary)',
                }}
              >
                {active && (
                  <motion.span
                    layoutId={`nav-active-${uiStyle}`}
                    transition={{ type: 'spring', stiffness: 380, damping: 32 }}
                    className="absolute inset-0 rounded-xl"
                    style={{ background: 'var(--surface-hover)' }}
                  />
                )}
                <Icon className="relative z-10 h-3.5 w-3.5 shrink-0" />
                <span className="relative z-10 truncate">{tab.label}</span>
              </button>
            )
          })}
        </motion.nav>

        {/* Style & Custom Palette Section */}
        <motion.div
          layoutId="shell-appearance-capsule"
          layout="position"
          transition={SHELL_MORPH_SPRING}
          className="space-y-1.5 pt-2"
          style={{ borderTop: '1px solid var(--border-subtle)', willChange: 'transform' }}
        >
          <ThemeStylePills uiStyle={uiStyle} compact />
          <div className="flex items-center justify-between gap-1.5">
            <ColorPalettePopover
              uiStyle={uiStyle}
              effectiveDark={effectiveDark}
              customPaletteEnabled={customPaletteEnabled}
              activeCustomPalette={activeCustomPalette}
              savedCustomPalettes={savedCustomPalettes}
              placement="right-end"
            />
            <DarkModeButton uiStyle={uiStyle} colorMode={colorMode} effectiveDark={effectiveDark} />
          </div>
        </motion.div>
      </div>

      {/* Unified Eye Library inside Codex Left Sidebar on Workspace Tab */}
      {navIndex === 0 ? (
        <motion.div
          layoutId="shell-asset-library"
          layout="position"
          transition={SHELL_MORPH_SPRING}
          className="mt-2.5 flex min-h-0 flex-1 flex-col overflow-hidden pt-2.5"
          style={{ borderTop: '1px solid var(--border-subtle)', borderRadius: 12, willChange: 'transform' }}
        >
          <AssetLibraryContent
            workspace={workspace}
            uiStyle={uiStyle}
            onOpenEyeLibrary={props.onOpenEyeLibrary}
          />
        </motion.div>
      ) : (
        <div className="flex-1" />
      )}

      {/* Bottom Quiet Status + Cloud Drive */}
      <div className="mt-2 shrink-0 space-y-1.5 pt-2" style={{ borderTop: '1px solid var(--border-subtle)' }}>
        <div className="flex items-center px-1 text-[10px]" style={{ color: 'var(--text-muted)' }}>
          <span className="truncate">{statusMessage}</span>
        </div>
        <button
          type="button"
          onClick={() => sendCmd('openCloudDrive')}
          className="flex w-full cursor-pointer items-center justify-between gap-1.5 rounded-xl px-2.5 py-1.5 text-[10.5px] font-medium transition-colors hover:opacity-85"
          style={{
            background: 'var(--surface-muted)',
            color: 'var(--text-secondary)',
          }}
          title={cloudDriveTip}
        >
          <span className="flex items-center gap-1.5 truncate">
            <Cloud className="h-3 w-3 shrink-0" />
            <span className="truncate">网盘 · 9tv6</span>
          </span>
          <span className="font-mono-num text-[9.5px] opacity-70">v{versionName}</span>
        </button>
      </div>
    </aside>
  )
}

export function AntigravityBottomDock(props: ShellChromeProps) {
  const { navIndex, statusMessage, uiStyle } = props
  const { dims, bottomScale } = usePanelDimensions()
  return (
    <motion.div
      data-panel-scale="true"
      initial={{ opacity: 0 }}
      animate={{ opacity: 1 }}
      transition={{ duration: 0.18 }}
      className="relative z-20 flex shrink-0 items-center justify-between gap-3 px-4 pb-2 select-none"
      style={{
        height: `${Math.max(44, dims.bottomHeight + 12)}px`,
        ['--p-scale' as string]: bottomScale.toFixed(3),
      }}
    >
      {/* Left Status Pill */}
      <div
        className="dock-frosted hidden max-w-[280px] items-center rounded-full px-3 py-1 text-[10.5px] md:flex"
        style={{ color: 'var(--text-secondary)' }}
      >
        <span className="truncate">{statusMessage}</span>
      </div>

      {/* Center: Floating Bottom Navigation Dock */}
      <motion.nav
        layoutId="shell-nav-capsule"
        layout="position"
        transition={SHELL_MORPH_SPRING}
        className="dock-frosted mx-auto flex items-center gap-1 rounded-full p-1"
        style={{ willChange: 'transform' }}
      >
        {NAV_TABS.map((tab) => {
          const active = navIndex === tab.idx
          const Icon = tab.icon
          return (
            <button
              key={tab.idx}
              type="button"
              data-demo={`nav-${tab.idx}`}
              onClick={() => sendCmd('switchTab', { index: tab.idx })}
              className="relative flex cursor-pointer items-center gap-1.5 rounded-full px-3.5 py-1 text-[11.5px] font-medium whitespace-nowrap transition-colors"
              style={{
                color: active ? 'var(--surface-active-fg)' : 'var(--text-secondary)',
              }}
            >
              {active && (
                <motion.span
                  layoutId={`nav-active-${uiStyle}`}
                  transition={{ type: 'spring', stiffness: 360, damping: 30 }}
                  className="absolute inset-0 rounded-full"
                  style={{
                    background: 'var(--surface-active)',
                  }}
                />
              )}
              <Icon className="relative z-10 h-3.5 w-3.5" />
              <span className="relative z-10">{tab.label}</span>
            </button>
          )
        })}
      </motion.nav>

      {/* Right Floating Cloud Capsule */}
      <button
        type="button"
        onClick={() => sendCmd('openCloudDrive')}
        className="dock-frosted hidden cursor-pointer items-center gap-1.5 rounded-full px-3 py-1 text-[10.5px] font-medium transition-opacity hover:opacity-85 md:flex"
        style={{ color: 'var(--accent-soft-fg)' }}
      >
        <Cloud className="h-3 w-3" />
        <span>天翼云盘 · 9tv6</span>
      </button>
    </motion.div>
  )
}

export function ClaudeBottomPromptBar(props: ShellChromeProps) {
  const { statusMessage, assetCount, hasAssets, onOpenProjectHub, workspace } = props
  const { dims, bottomScale } = usePanelDimensions()
  return (
    <motion.footer
      data-panel-scale="true"
      initial={{ opacity: 0 }}
      animate={{ opacity: 1 }}
      transition={{ duration: 0.18 }}
      className="relative z-20 mx-2.5 mb-2 flex shrink-0 items-center justify-between gap-3 rounded-lg px-3 text-[11px]"
      style={{
        background: 'var(--sidebar-bg)',
        border: '1px solid var(--border-strong)',
        color: 'var(--text-secondary)',
        height: `${dims.bottomHeight}px`,
        ['--p-scale' as string]: bottomScale.toFixed(3),
      }}
    >
      <div className="font-mono-num flex min-w-0 items-center gap-2 truncate">
        <span className="font-bold" style={{ color: 'var(--accent)' }}>
          ❯
        </span>
        <span className="truncate">
          {statusMessage} · {assetCount} 组素材
        </span>
      </div>

      <div className="font-mono-num flex shrink-0 items-center gap-1.5">
        <button
          type="button"
          onClick={() => onOpenProjectHub('save')}
          className="cursor-pointer rounded px-2 py-0.5 text-[10.5px] font-semibold transition-colors hover:opacity-85"
          style={{ background: 'var(--surface)', border: '1px solid var(--border-strong)', color: 'var(--text-primary)' }}
        >
          /save
        </button>
        <button
          type="button"
          onClick={() => onOpenProjectHub('load')}
          className="cursor-pointer rounded px-2 py-0.5 text-[10.5px] font-medium transition-colors hover:opacity-85"
          style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
        >
          /open-proj
        </button>
        <button
          type="button"
          onClick={() => sendCmd('openImportPicker')}
          className="cursor-pointer rounded px-2 py-0.5 text-[10.5px] font-medium transition-colors hover:opacity-85"
          style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
        >
          /import
        </button>
        <button
          type="button"
          disabled={!hasAssets}
          onClick={() => sendCmd('relayout')}
          className="flex cursor-pointer items-center gap-1 rounded px-2 py-0.5 text-[10.5px] font-medium transition-colors hover:opacity-85 disabled:opacity-40"
          style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
        >
          <RefreshCw className="h-2.5 w-2.5" />
          <span>/relayout</span>
        </button>
        <button
          type="button"
          disabled={!hasAssets}
          onClick={() => sendCmd('exportPrintPsd')}
          title={workspace.exportPrintPsdTooltip}
          className="cursor-pointer rounded px-2 py-0.5 text-[10.5px] font-medium transition-opacity hover:opacity-90 disabled:opacity-40"
          style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
        >
          /export-psd
        </button>
        <button
          type="button"
          disabled={!hasAssets}
          onClick={() => sendCmd('exportPrintPdf')}
          className="cursor-pointer rounded px-2 py-0.5 text-[10.5px] font-semibold transition-opacity hover:opacity-90 disabled:opacity-40"
          style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
        >
          /export-pdf
        </button>
        <button
          type="button"
          onClick={() => sendCmd('openCloudDrive')}
          className="cursor-pointer rounded px-2 py-0.5 text-[10.5px] font-medium transition-opacity hover:opacity-85"
          style={{ background: 'var(--accent-soft)', color: 'var(--accent-soft-fg)' }}
        >
          /cloud:9tv6
        </button>
      </div>
    </motion.footer>
  )
}
