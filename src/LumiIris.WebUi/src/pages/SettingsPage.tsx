import React from 'react'
import { motion } from 'motion/react'
import {
  CheckCircle2,
  Cloud,
  Download,
  ExternalLink,
  FolderOpen,
  RefreshCw,
  Trash2,
} from 'lucide-react'
import { sendCmd } from '../bridge'
import { ColorPaletteStudioSection } from '../components/ColorPalettePopover'
import { PanelSection, SegmentedControl, ToggleRow } from '../components/UiPrimitives'
import type {
  CustomThemePalette,
  DesktopLayoutDensity,
  DesktopUiThemeStyle,
  SettingsStateDto,
  ThemeColorMode,
} from '../types'

interface ThemePreviewSpec {
  id: DesktopUiThemeStyle
  name: string
  tagline: string
  shellBg: string
  stageBg: string
  accent: string
  halo: boolean
  quiet: boolean
  layoutKind: 'grid' | 'claude' | 'antigravity' | 'codex'
}

const THEME_GALLERY: ThemePreviewSpec[] = [
  {
    id: 'REUI',
    name: 'REUI 极简风',
    tagline: '1px 精确网格线框 · 锐利方形切换 · 工程面板分割线',
    shellBg: '#f4f4f5',
    stageBg: '#ffffff',
    accent: '#09090b',
    halo: false,
    quiet: false,
    layoutKind: 'grid',
  },
  {
    id: 'CLAUDE_CODE',
    name: 'Claude Code 风',
    tagline: '暖纸面配色 · 下划线页签 · 底部命令栏',
    shellBg: '#ece8de',
    stageBg: '#faf8f2',
    accent: '#d97757',
    halo: false,
    quiet: false,
    layoutKind: 'claude',
  },
  {
    id: 'ANTIGRAVITY',
    name: '反重力 Antigravity 风',
    tagline: '清爽无外圈 · 三栏独立卡片 · 底部悬浮导航',
    shellBg: '#eef1f5',
    stageBg: '#ffffff',
    accent: '#2563eb',
    halo: false,
    quiet: false,
    layoutKind: 'antigravity',
  },
  {
    id: 'CODEX',
    name: 'Codex 素雅风',
    tagline: '全高左侧栏 · 极简纯白画台 · 胶囊控件',
    shellBg: '#f9f9f9',
    stageBg: '#ffffff',
    accent: '#0d0d0d',
    halo: false,
    quiet: true,
    layoutKind: 'codex',
  },
]

export function SettingsPage({
  settings,
  currentProjectId,
  uiStyle,
  colorMode,
  effectiveDark,
  layoutDensity,
  customPaletteEnabled,
  activeCustomPalette,
  savedCustomPalettes,
  onOpenProjectSave,
}: {
  settings: SettingsStateDto
  currentProjectId?: string
  uiStyle: DesktopUiThemeStyle
  colorMode: ThemeColorMode
  effectiveDark: boolean
  layoutDensity: DesktopLayoutDensity
  customPaletteEnabled: boolean
  activeCustomPalette?: CustomThemePalette | null
  savedCustomPalettes: CustomThemePalette[]
  onOpenProjectSave?: () => void
}) {
  return (
    <div className="h-full overflow-y-auto px-6 py-5" style={{ background: uiStyle === 'ANTIGRAVITY' ? 'transparent' : 'var(--stage-bg)' }}>
      <div className="mx-auto max-w-4xl space-y-5">
        <div>
          <h1 className="font-display text-xl font-semibold">界面主题与更新</h1>
        </div>

        {/* 4-Theme Gallery Selector */}
        <PanelSection title="界面主题" uiStyle={uiStyle}>
          <div className="grid grid-cols-2 gap-3 lg:grid-cols-4">
            {THEME_GALLERY.map((theme) => {
              const active = uiStyle === theme.id
              return (
                <motion.button
                  key={theme.id}
                  type="button"
                  whileTap={{ scale: 0.98 }}
                  onClick={() => sendCmd('setUiStyle', { style: theme.id })}
                  className="flex cursor-pointer flex-col overflow-hidden p-2.5 text-left transition-colors"
                  style={{
                    background: 'var(--surface)',
                    border: active ? `2px solid ${theme.accent}` : '1px solid var(--border-subtle)',
                    borderRadius: '12px',
                  }}
                >
                  {/* Structural miniature wireframe matching each shell's genuine topology */}
                  <div
                    className="mb-2.5 flex h-24 w-full flex-col overflow-hidden rounded-lg border border-black/[0.06] p-1.5"
                    style={{
                      background: theme.shellBg,
                    }}
                  >
                    {theme.layoutKind === 'codex' && (
                      <div className="flex h-full gap-1">
                        <div className="flex w-7 shrink-0 flex-col justify-between rounded bg-black/[0.04] p-1">
                          <div className="space-y-1">
                            <div className="h-1.5 w-1.5 rounded-full bg-[#10a37f]" />
                            <div className="h-1.5 w-full rounded bg-black/20" />
                            <div className="h-1.5 w-4/5 rounded bg-black/10" />
                            <div className="h-1.5 w-4/5 rounded bg-black/10" />
                          </div>
                          <div className="h-1.5 w-full rounded bg-black/15" />
                        </div>
                        <div className="flex flex-1 flex-col justify-between rounded bg-white p-1.5">
                          <div className="flex justify-end gap-1">
                            <span className="h-1.5 w-5 rounded-full bg-black" />
                          </div>
                          <div className="mx-auto h-7 w-7 rounded-full border border-dashed border-black/20 bg-black/[0.03]" />
                          <div className="h-1 w-10 self-center rounded-full bg-black/10" />
                        </div>
                      </div>
                    )}

                    {theme.layoutKind === 'antigravity' && (
                      <div className="flex h-full flex-col justify-between gap-1">
                        <div className="flex items-center justify-between px-0.5">
                          <span className="h-1.5 w-6 rounded bg-slate-900/20" />
                          <span className="h-1.5 w-6 rounded" style={{ background: theme.accent }} />
                        </div>
                        <div className="flex flex-1 gap-1">
                          <div className="w-4 rounded-md border border-slate-900/10 bg-white" />
                          <div className="flex flex-1 items-center justify-center rounded-md border border-slate-900/10 bg-white">
                            <div className="h-5 w-5 rounded-full border border-blue-500/40 bg-blue-50" />
                          </div>
                          <div className="w-5 rounded-md border border-slate-900/10 bg-white" />
                        </div>
                        <div className="mx-auto h-2 w-14 rounded-full border border-slate-900/10 bg-white" />
                      </div>
                    )}

                    {theme.layoutKind === 'claude' && (
                      <div
                        className="flex h-full flex-col justify-between overflow-hidden rounded-md border border-black/10 p-1"
                        style={{ background: theme.stageBg }}
                      >
                        <div className="flex items-center gap-1 border-b border-black/10 pb-0.5">
                          <span className="h-1.5 w-1.5 rounded-full" style={{ background: theme.accent }} />
                          <span className="h-1 w-6 bg-black/15" />
                          <span className="ml-auto h-1 w-4 border-b-2" style={{ borderColor: theme.accent }} />
                        </div>
                        <div className="flex flex-1 items-center gap-1 py-0.5">
                          <div className="h-full w-4 border-r border-black/10" />
                          <div className="mx-auto h-5 w-5 rounded-full border border-dashed border-black/25" />
                          <div className="h-full w-5 border-l-2 bg-white/70" style={{ borderLeftColor: theme.accent }} />
                        </div>
                        <div className="flex items-center gap-1 rounded border border-black/10 bg-[#ece8de] px-1 py-0.5">
                          <span className="text-[7px] font-bold" style={{ color: theme.accent }}>❯</span>
                          <span className="h-1 flex-1 rounded bg-black/15" />
                        </div>
                      </div>
                    )}

                    {theme.layoutKind === 'grid' && (
                      <div className="flex h-full flex-col border border-black/15 bg-white">
                        <div className="flex h-2.5 items-center justify-between border-b border-black/15 px-1">
                          <span className="h-1 w-5 bg-black/30" />
                          <span className="h-1.5 w-6 rounded-xs bg-black" />
                        </div>
                        <div className="flex flex-1">
                          <div className="w-5 border-r border-black/15 bg-zinc-50" />
                          <div className="flex flex-1 items-center justify-center">
                            <div className="h-6 w-6 rounded-full border border-zinc-400" />
                          </div>
                          <div className="w-6 border-l border-black/15 bg-zinc-50" />
                        </div>
                        <div className="h-2 border-t border-black/15 bg-zinc-50" />
                      </div>
                    )}
                  </div>

                  <div className="flex items-center justify-between gap-1">
                    <span className="font-display text-xs font-semibold" style={{ color: 'var(--text-primary)' }}>
                      {theme.name}
                    </span>
                    {active && <CheckCircle2 className="h-3.5 w-3.5 shrink-0" style={{ color: theme.accent }} />}
                  </div>
                  <p className="mt-1 text-[10.5px] leading-snug" style={{ color: 'var(--text-muted)' }}>
                    {theme.tagline}
                  </p>
                </motion.button>
              )
            })}
          </div>

          <div className="grid grid-cols-1 gap-3 pt-2 md:grid-cols-2">
            <div>
              <div className="mb-1 text-[11px] font-medium" style={{ color: 'var(--text-secondary)' }}>
                明暗模式
              </div>
              <SegmentedControl<ThemeColorMode>
                layoutId="set-dark-seg"
                uiStyle={uiStyle}
                value={colorMode}
                onChange={(v) => sendCmd('setColorMode', { mode: v })}
                options={[
                  { value: 'SYSTEM', label: '跟随系统' },
                  { value: 'LIGHT', label: '浅色画室' },
                  { value: 'PRO_DARK', label: '深色暗房' },
                ]}
              />
            </div>
            <div>
              <div className="mb-1 text-[11px] font-medium" style={{ color: 'var(--text-secondary)' }}>
                工作台留白密度
              </div>
              <SegmentedControl<DesktopLayoutDensity>
                layoutId="set-dens-seg"
                uiStyle={uiStyle}
                value={layoutDensity}
                onChange={(v) => sendCmd('setLayoutDensity', { density: v })}
                options={[
                  { value: 'COZY', label: '舒适留白' },
                  { value: 'COMPACT', label: '紧凑高密度' },
                ]}
              />
            </div>
          </div>

          <div className="pt-2">
            <ColorPaletteStudioSection
              uiStyle={uiStyle}
              effectiveDark={effectiveDark}
              customPaletteEnabled={customPaletteEnabled}
              activeCustomPalette={activeCustomPalette}
              savedCustomPalettes={savedCustomPalettes}
            />
          </div>

          <div className="flex flex-wrap items-center justify-between gap-2 pt-2" style={{ borderTop: '1px solid var(--border-subtle)' }}>
            <div className="min-w-0 flex-1">
              <div className="flex items-center gap-1.5 text-xs font-medium">
                <span>默认导出位置</span>
                {settings.isCustomExportDirectory && (
                  <span
                    className="rounded px-1.5 py-0.5 text-[10px] font-medium"
                    style={{ background: 'var(--accent-soft)', color: 'var(--accent-soft-fg)' }}
                  >
                    已自定义
                  </span>
                )}
              </div>
              <div
                className="font-mono-num truncate text-[11px]"
                style={{ color: 'var(--text-muted)' }}
                title={settings.exportDirectoryPath}
              >
                {settings.exportDirectoryPath}
              </div>
            </div>
            <div className="flex shrink-0 flex-wrap items-center gap-1.5">
              <button
                type="button"
                onClick={() => sendCmd('pickExportDirectory')}
                className="flex cursor-pointer items-center gap-1 rounded-lg px-2.5 py-1.5 text-xs font-semibold"
                style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
              >
                <FolderOpen className="h-3.5 w-3.5" />
                <span>更改位置</span>
              </button>
              {settings.isCustomExportDirectory && (
                <button
                  type="button"
                  onClick={() => sendCmd('resetExportDirectory')}
                  className="cursor-pointer rounded-lg px-2.5 py-1.5 text-xs font-medium"
                  style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
                >
                  恢复默认
                </button>
              )}
              <button
                type="button"
                onClick={() => sendCmd('openExportDirectory')}
                className="flex cursor-pointer items-center gap-1 rounded-lg px-2.5 py-1.5 text-xs font-medium"
                style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
              >
                <span>打开</span>
              </button>
            </div>
          </div>

          <div className="space-y-2 pt-2" style={{ borderTop: '1px solid var(--border-subtle)' }}>
            <ToggleRow
              label="导出后直接存入文件夹（不弹询问窗）"
              hint="开启后点导出直接保存并轻提示「已导出成功」；关闭则每次弹出“存入 / 另存为”提示窗"
              checked={settings.directSaveExportWithoutPrompt ?? true}
              onChange={(v) => sendCmd('setDirectSaveExport', { value: v })}
            />
            <ToggleRow
              label="存入导出文件夹后自动打开文件夹"
              hint="关闭后点击导出或存入文件夹不再每次自动弹出资源管理器"
              checked={settings.autoOpenFolderAfterExport ?? false}
              onChange={(v) => sendCmd('setAutoOpenFolderAfterExport', { value: v })}
            />
          </div>

          {settings.isWindowsPlatform && (
            <div className="flex flex-wrap items-center justify-between gap-2 pt-2" style={{ borderTop: '1px solid var(--border-subtle)' }}>
              <div className="min-w-0">
                <div className="text-xs font-medium">桌面与开始菜单快捷方式</div>
                <div className="text-[11px]" style={{ color: 'var(--text-muted)' }}>
                  {settings.shortcutStatusText}
                </div>
              </div>
              <div className="flex gap-2">
                <button
                  type="button"
                  onClick={() => sendCmd('createDesktopShortcut')}
                  className="cursor-pointer rounded-lg px-3 py-1.5 text-xs font-medium"
                  style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
                >
                  创建桌面快捷方式
                </button>
                {settings.canInstallToLocalPrograms && (
                  <button
                    type="button"
                    onClick={() => sendCmd('installToLocalPrograms')}
                    className="cursor-pointer rounded-lg px-3 py-1.5 text-xs font-semibold"
                    style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
                  >
                    安装到本机目录
                  </button>
                )}
              </div>
            </div>
          )}
        </PanelSection>

        {/* Update Center */}
        <PanelSection
          title={`电脑版独立更新中心 · v${settings.currentVersionName}`}
          subtitle={`${settings.currentPlatformLabel} · ${settings.isolatedUpdateRepoHint}`}
          uiStyle={uiStyle}
          action={
            <div className="flex gap-2">
              <button
                type="button"
                onClick={() => sendCmd('openDesktopReleasePage')}
                className="flex cursor-pointer items-center gap-1 rounded-lg px-3 py-1.5 text-xs font-medium"
                style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
              >
                <ExternalLink className="h-3.5 w-3.5" />
                <span>发行主页</span>
              </button>
              <button
                type="button"
                disabled={settings.isCheckingUpdate}
                onClick={() => sendCmd('checkForUpdates')}
                className="flex cursor-pointer items-center gap-1 rounded-lg px-3 py-1.5 text-xs font-semibold disabled:opacity-45"
                style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
              >
                <RefreshCw className={`h-3.5 w-3.5 ${settings.isCheckingUpdate ? 'animate-spin' : ''}`} />
                <span>检查新版本</span>
              </button>
            </div>
          }
        >
          <ToggleRow
            label="启动软件时自动静默检查电脑端新版本"
            checked={settings.autoCheckUpdateOnLaunch}
            onChange={(v) => sendCmd('setAutoCheckUpdate', { value: v })}
          />
          <div className="rounded-lg p-2.5 text-xs" style={{ background: 'var(--surface-muted)', color: 'var(--text-primary)' }}>
            {settings.updateStatusText}
          </div>
          {settings.isDownloadingUpdate && (
            <div className="space-y-1">
              <div className="h-2 w-full overflow-hidden rounded-full" style={{ background: 'var(--border-subtle)' }}>
                <div
                  className="h-full transition-[width] duration-150"
                  style={{ width: `${settings.downloadProgressPercent}%`, background: 'var(--accent)' }}
                />
              </div>
              <div className="font-mono-num text-[11px]" style={{ color: 'var(--text-muted)' }}>
                正在下载校验安装包 ({settings.downloadProgressPercent}%)...
              </div>
            </div>
          )}
          <div className="flex flex-wrap gap-2">
            {settings.availableUpdate && (
              <button
                type="button"
                disabled={settings.isDownloadingUpdate}
                onClick={() => sendCmd('downloadAndInstallUpdate')}
                className="flex cursor-pointer items-center gap-1.5 rounded-lg px-3.5 py-1.5 text-xs font-semibold disabled:opacity-45"
                style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
              >
                <Download className="h-3.5 w-3.5" />
                <span>立即下载桌面端安装包并安装</span>
              </button>
            )}
            <button
              type="button"
              onClick={() => sendCmd('openFallbackDownloadLink')}
              className="flex cursor-pointer items-center gap-1.5 rounded-lg px-3.5 py-1.5 text-xs font-medium"
              style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
            >
              <Cloud className="h-3.5 w-3.5" />
              <span>
                {settings.showFallbackLinkPrompt
                  ? '直连失败 · 跳转天翼云盘 (自动复制码 9tv6)'
                  : '一键跳转天翼云盘 (提取码 9tv6)'}
              </span>
            </button>
          </div>
        </PanelSection>

        {/* Saved Projects */}
        <PanelSection
          title="本地历史工程存档"
          uiStyle={uiStyle}
          action={
            <div className="flex flex-wrap gap-1.5">
              {onOpenProjectSave && (
                <button
                  type="button"
                  onClick={onOpenProjectSave}
                  className="cursor-pointer rounded-lg px-2.5 py-1 text-xs font-semibold"
                  style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
                >
                  保存当前工程
                </button>
              )}
              <button
                type="button"
                onClick={() => sendCmd('openProjectFile')}
                className="cursor-pointer rounded-lg px-2.5 py-1 text-xs font-medium"
                style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
              >
                读取 .lumi 文件...
              </button>
              <button
                type="button"
                onClick={() => sendCmd('refreshSavedProjects')}
                className="cursor-pointer rounded-lg px-2.5 py-1 text-xs"
                style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
              >
                刷新工程
              </button>
            </div>
          }
        >
          {settings.savedProjects.length === 0 ? (
            <div className="py-3 text-center text-xs" style={{ color: 'var(--text-muted)' }}>
              暂无本地存档工程
            </div>
          ) : (
            <div className="space-y-1.5">
              {settings.savedProjects.map((p) => {
                const isCurrent = p.id === currentProjectId
                return (
                  <div
                    key={p.id}
                    className="flex items-center justify-between gap-2 rounded-lg p-2.5"
                    style={{
                      background: isCurrent ? 'var(--accent-soft)' : 'var(--surface-muted)',
                      border: isCurrent ? '1px solid var(--accent)' : '1px solid var(--border-subtle)',
                    }}
                  >
                    <div className="min-w-0">
                      <div className="flex items-center gap-1.5">
                        <span className="truncate text-xs font-semibold">{p.name}</span>
                        {isCurrent && (
                          <span
                            className="shrink-0 rounded-full px-2 py-0.2 text-[10px] font-semibold"
                            style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
                          >
                            当前使用中
                          </span>
                        )}
                      </div>
                      <div className="font-mono-num text-[10.5px]" style={{ color: 'var(--text-muted)' }}>
                        {p.subtitle}
                      </div>
                    </div>
                    <div className="flex shrink-0 items-center gap-1.5">
                      <button
                        type="button"
                        disabled={isCurrent}
                        onClick={() => sendCmd('loadSavedProject', { id: p.id })}
                        className="cursor-pointer rounded-lg px-3 py-1 text-xs font-medium disabled:opacity-45"
                        style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
                      >
                        {isCurrent ? '已载入' : '载入工程'}
                      </button>
                      <button
                        type="button"
                        onClick={() => sendCmd('exportSavedProjectBundle', { id: p.id })}
                        className="cursor-pointer rounded-lg px-2.5 py-1 text-xs"
                        style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
                      >
                        导出 .lumi
                      </button>
                      <button
                        type="button"
                        disabled={isCurrent}
                        onClick={() => sendCmd('deleteSavedProject', { id: p.id })}
                        className="flex h-7 w-7 cursor-pointer items-center justify-center rounded-lg text-red-500 hover:bg-red-500/10 disabled:opacity-30"
                      >
                        <Trash2 className="h-3.5 w-3.5" />
                      </button>
                    </div>
                  </div>
                )
              })}
            </div>
          )}
        </PanelSection>

        {/* Notices & Resource Packs */}
        <PanelSection
          title="云端公告与高光素材包"
          uiStyle={uiStyle}
          action={
            <button
              type="button"
              onClick={() => sendCmd('refreshNoticesAndPacks')}
              className="cursor-pointer rounded-lg px-2.5 py-1 text-xs"
              style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
            >
              同步远端
            </button>
          }
        >
          {settings.remotePacks.length === 0 ? (
            <div className="py-2 text-xs" style={{ color: 'var(--text-muted)' }}>
              暂无云端待同步高光包（高光叠加已在调色弹窗内置常用包）
            </div>
          ) : (
            settings.remotePacks.map((pack) => (
              <div
                key={pack.id}
                className="flex items-center justify-between gap-2 rounded-lg p-2.5"
                style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
              >
                <div>
                  <div className="text-xs font-semibold">{pack.name}</div>
                  <div className="text-[11px]" style={{ color: 'var(--text-muted)' }}>
                    {pack.description}
                  </div>
                </div>
                <button
                  type="button"
                  onClick={() => sendCmd('downloadHighlightPack', { id: pack.id })}
                  className="cursor-pointer rounded-lg px-3 py-1 text-xs font-semibold"
                  style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
                >
                  下载安装
                </button>
              </div>
            ))
          )}
        </PanelSection>

        {/* Developer Endpoint */}
        <PanelSection
          title="开发者自定义更新源"
          uiStyle={uiStyle}
          action={
            <ToggleRow
              label=""
              checked={settings.developerModeEnabled}
              onChange={(v) => sendCmd('setDeveloperMode', { value: v })}
            />
          }
        >
          {settings.developerModeEnabled && (
            <div className="space-y-2">
              <div className="flex gap-2">
                <input
                  type="text"
                  defaultValue={settings.serverBaseUrl}
                  onBlur={(e) => sendCmd('updateServerUrls', { serverBaseUrl: e.target.value })}
                  className="font-mono-num flex-1 rounded-lg px-2.5 py-1.5 text-xs outline-none"
                  style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
                />
                <button
                  type="button"
                  onClick={() => sendCmd('resetDefaultServerUrl')}
                  className="cursor-pointer rounded-lg px-3 py-1.5 text-xs"
                  style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
                >
                  重置默认
                </button>
                <button
                  type="button"
                  onClick={() => sendCmd('pingServer')}
                  className="cursor-pointer rounded-lg px-3 py-1.5 text-xs font-semibold"
                  style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
                >
                  连通测试
                </button>
              </div>
              <div className="text-[11px]" style={{ color: 'var(--text-muted)' }}>
                {settings.serverStatusText}
              </div>
            </div>
          )}
        </PanelSection>
      </div>
    </div>
  )
}
