import React, { useEffect, useMemo, useState } from 'react'
import {
  BookmarkPlus,
  Check,
  CheckSquare,
  Cloud,
  Download,
  ExternalLink,
  FilePlus2,
  FolderOpen,
  Layers,
  Library,
  Pencil,
  Save,
  Search,
  Sparkles,
  Square,
  Trash2,
  X,
} from 'lucide-react'
import { sendCmd } from '../bridge'
import { ModalShell, NumericSliderRow, SegmentedControl, ToggleRow } from './UiPrimitives'
import type {
  AssetEditDto,
  DesktopUiThemeStyle,
  FillStrategy,
  LayoutUnitMode,
  ModalsStateDto,
  MultiColorOrderMode,
  ProjectSummaryDto,
  StudioCatalog,
  WorkspaceStateDto,
} from '../types'

export function ModalsHost({
  modals,
  catalog,
  uiStyle,
  workspace,
  savedProjects,
  projectHubTab,
  onCloseProjectHub,
  onChangeProjectHubTab,
  eyeLibraryOpen = false,
  onCloseEyeLibrary,
}: {
  modals: ModalsStateDto
  catalog: StudioCatalog
  uiStyle: DesktopUiThemeStyle
  workspace: WorkspaceStateDto
  savedProjects: ProjectSummaryDto[]
  projectHubTab: 'save' | 'load' | null
  onCloseProjectHub: () => void
  onChangeProjectHubTab: (tab: 'save' | 'load') => void
  eyeLibraryOpen?: boolean
  onCloseEyeLibrary?: () => void
}) {
  return (
    <>
      {projectHubTab && (
        <ProjectHubModal
          tab={projectHubTab}
          onChangeTab={onChangeProjectHubTab}
          onClose={onCloseProjectHub}
          workspace={workspace}
          savedProjects={savedProjects}
          uiStyle={uiStyle}
        />
      )}
      {eyeLibraryOpen && onCloseEyeLibrary && (
        <EyeLibraryModal workspace={workspace} onClose={onCloseEyeLibrary} />
      )}
      {modals.psdImport && <PsdImportModal session={modals.psdImport} uiStyle={uiStyle} />}
      {modals.multiEyeSplit && <MultiEyeSplitModal pending={modals.multiEyeSplit} uiStyle={uiStyle} />}
      {modals.quickImport && <QuickImportModal draft={modals.quickImport} catalog={catalog} uiStyle={uiStyle} />}
      {modals.batchResize && <BatchResizeModal data={modals.batchResize} catalog={catalog} uiStyle={uiStyle} />}
      {modals.assetEdit && <AssetEditFissionModal data={modals.assetEdit} catalog={catalog} uiStyle={uiStyle} />}
      {modals.exportComplete && <ExportCompleteModal data={modals.exportComplete} uiStyle={uiStyle} />}
    </>
  )
}

function ProjectHubModal({
  tab,
  onChangeTab,
  onClose,
  workspace,
  savedProjects,
  uiStyle,
}: {
  tab: 'save' | 'load'
  onChangeTab: (tab: 'save' | 'load') => void
  onClose: () => void
  workspace: WorkspaceStateDto
  savedProjects: ProjectSummaryDto[]
  uiStyle: DesktopUiThemeStyle
}) {
  const [name, setName] = useState(workspace.projectName)

  useEffect(() => {
    setName(workspace.projectName)
  }, [workspace.projectName, workspace.currentProjectId])

  useEffect(() => {
    if (tab === 'load') {
      sendCmd('refreshSavedProjects')
    }
  }, [tab])

  const trimmedName = name.trim() || workspace.projectName || '未命名璃瞳工程'
  const copySuggestedName =
    trimmedName === workspace.projectName ? `${trimmedName} 副本` : trimmedName

  return (
    <ModalShell
      open
      title="工程保存与读取中心"
      subtitle={`当前工程「${workspace.projectName}」· ${workspace.assets.length} 组眼珠素材 · 独立打包全部原图与排版`}
      widthClass="max-w-2xl"
      onClose={onClose}
      footer={
        <button
          type="button"
          onClick={onClose}
          className="cursor-pointer rounded-lg px-4 py-1.5 text-xs font-medium"
          style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
        >
          关闭
        </button>
      }
    >
      <div className="space-y-4">
        <SegmentedControl<'save' | 'load'>
          layoutId="project-hub-tab"
          uiStyle={uiStyle}
          value={tab}
          onChange={onChangeTab}
          options={[
            { value: 'save', label: '保存当前工程 / 导出 .lumi' },
            { value: 'load', label: `读取 / 切换工程 (${savedProjects.length})` },
          ]}
        />

        {tab === 'save' ? (
          <div className="space-y-3.5">
            <div
              className="rounded-xl p-3"
              style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
            >
              <div className="mb-1.5 flex items-center justify-between gap-2">
                <span className="text-xs font-semibold">工程名称</span>
                {workspace.assets.length > 0 && (
                  <button
                    type="button"
                    onClick={() => setName(workspace.assets[0].name)}
                    className="cursor-pointer text-[11px] font-medium hover:underline"
                    style={{ color: 'var(--accent)' }}
                  >
                    用首款素材“{workspace.assets[0].name}”命名
                  </button>
                )}
              </div>
              <input
                type="text"
                value={name}
                onChange={(e) => setName(e.target.value)}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') {
                    sendCmd('saveProject', { name: trimmedName })
                    onClose()
                  }
                }}
                placeholder="输入便于日后查找的工程名称..."
                className="w-full rounded-lg px-3 py-2 text-xs outline-none"
                style={{
                  background: 'var(--stage-bg)',
                  border: '1px solid var(--border-strong)',
                  color: 'var(--text-primary)',
                }}
              />
              <div className="font-mono-num mt-1.5 text-[10.5px]" style={{ color: 'var(--text-muted)' }}>
                {workspace.currentPlanSummary}
              </div>
            </div>

            <div className="grid grid-cols-1 gap-2.5 sm:grid-cols-2">
              <button
                type="button"
                onClick={() => {
                  sendCmd('saveProject', { name: trimmedName })
                  onClose()
                }}
                className="flex cursor-pointer flex-col items-start gap-1 rounded-xl p-3 text-left transition-opacity hover:opacity-90"
                style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
              >
                <div className="flex items-center gap-1.5 text-xs font-semibold">
                  <Save className="h-4 w-4" />
                  <span>保存当前工程（更新存档）</span>
                </div>
                <span className="text-[10.5px] opacity-85">
                  立即将名称、素材、排版参数写入本机工程库，随时打开软件恢复
                </span>
              </button>

              <button
                type="button"
                onClick={() => {
                  sendCmd('saveProjectAsCopy', { name: copySuggestedName })
                  onClose()
                }}
                className="flex cursor-pointer flex-col items-start gap-1 rounded-xl p-3 text-left transition-colors hover:opacity-90"
                style={{
                  background: 'var(--surface)',
                  border: '1px solid var(--border-strong)',
                  color: 'var(--text-primary)',
                }}
              >
                <div className="flex items-center gap-1.5 text-xs font-semibold">
                  <FilePlus2 className="h-4 w-4" style={{ color: 'var(--accent)' }} />
                  <span>另存为新工程副本</span>
                </div>
                <span className="text-[10.5px]" style={{ color: 'var(--text-muted)' }}>
                  在本机工程库保留旧版并新建一份“{copySuggestedName}”独立存档
                </span>
              </button>
            </div>

            <button
              type="button"
              onClick={() => {
                sendCmd('exportProjectBundle', { name: trimmedName })
                onClose()
              }}
              className="flex w-full cursor-pointer items-center justify-between gap-3 rounded-xl p-3.5 text-left transition-colors hover:opacity-90"
              style={{
                background: 'var(--accent-soft)',
                border: '1px solid var(--border-strong)',
                color: 'var(--accent-soft-fg)',
              }}
            >
              <div className="min-w-0">
                <div className="flex items-center gap-1.5 text-xs font-semibold">
                  <Download className="h-4 w-4 shrink-0" />
                  <span>保存 / 导出 .lumi 工程文件到电脑文件夹...</span>
                </div>
                <div className="mt-0.5 text-[10.5px] opacity-85">
                  将全部眼珠原图与完整排版打包成单个独立 .lumi 文件，移动目录或换电脑都不会丢图
                </div>
              </div>
              <span
                className="shrink-0 rounded-lg px-2.5 py-1 text-[11px] font-semibold"
                style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
              >
                选择保存位置
              </span>
            </button>
          </div>
        ) : (
          <div className="space-y-3">
            <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
              <button
                type="button"
                onClick={() => {
                  sendCmd('openProjectFile')
                  onClose()
                }}
                className="flex cursor-pointer items-center justify-center gap-2 rounded-xl px-3.5 py-2.5 text-xs font-semibold transition-opacity hover:opacity-90"
                style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
              >
                <FolderOpen className="h-4 w-4" />
                <span>从电脑读取 .lumi 工程文件...</span>
              </button>
              <button
                type="button"
                onClick={() => {
                  sendCmd('newProject')
                  onClose()
                }}
                className="flex cursor-pointer items-center justify-center gap-2 rounded-xl px-3.5 py-2.5 text-xs font-medium transition-colors hover:opacity-90"
                style={{
                  background: 'var(--surface)',
                  border: '1px solid var(--border-strong)',
                  color: 'var(--text-primary)',
                }}
              >
                <FilePlus2 className="h-4 w-4" />
                <span>新建空白排版工程</span>
              </button>
            </div>

            <div className="space-y-1.5">
              <div className="flex items-center justify-between px-0.5">
                <span className="text-[11px] font-semibold" style={{ color: 'var(--text-secondary)' }}>
                  本机工程存档历史 ({savedProjects.length})
                </span>
                <button
                  type="button"
                  onClick={() => sendCmd('refreshSavedProjects')}
                  className="cursor-pointer text-[11px] hover:underline"
                  style={{ color: 'var(--accent)' }}
                >
                  刷新列表
                </button>
              </div>

              {savedProjects.length === 0 ? (
                <div
                  className="rounded-xl py-8 text-center text-xs"
                  style={{ background: 'var(--surface-muted)', color: 'var(--text-muted)' }}
                >
                  暂无历史工程存档，点击上方“保存当前工程”即可存档
                </div>
              ) : (
                <div className="max-h-72 space-y-1.5 overflow-y-auto pr-1">
                  {savedProjects.map((p) => {
                    const isCurrent = p.id === workspace.currentProjectId
                    return (
                      <div
                        key={p.id}
                        className="flex items-center justify-between gap-2 rounded-xl p-2.5"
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
                          <div className="font-mono-num mt-0.5 text-[10.5px]" style={{ color: 'var(--text-muted)' }}>
                            {p.subtitle}
                          </div>
                        </div>
                        <div className="flex shrink-0 items-center gap-1.5">
                          <button
                            type="button"
                            disabled={isCurrent}
                            onClick={() => {
                              sendCmd('loadSavedProject', { id: p.id })
                              onClose()
                            }}
                            className="cursor-pointer rounded-lg px-2.5 py-1 text-[11px] font-semibold disabled:cursor-default disabled:opacity-45"
                            style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
                          >
                            {isCurrent ? '已载入' : '读取'}
                          </button>
                          <button
                            type="button"
                            title="打包导出为 .lumi 文件"
                            onClick={() => sendCmd('exportSavedProjectBundle', { id: p.id })}
                            className="cursor-pointer rounded-lg px-2 py-1 text-[11px]"
                            style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
                          >
                            导出
                          </button>
                          <button
                            type="button"
                            title="删除此工程存档"
                            disabled={isCurrent}
                            onClick={() => sendCmd('deleteSavedProject', { id: p.id })}
                            className="flex h-7 w-7 cursor-pointer items-center justify-center rounded-lg text-red-500 hover:bg-red-500/10 disabled:cursor-not-allowed disabled:opacity-30"
                          >
                            <Trash2 className="h-3.5 w-3.5" />
                          </button>
                        </div>
                      </div>
                    )
                  })}
                </div>
              )}
            </div>
          </div>
        )}
      </div>
    </ModalShell>
  )
}

function PsdImportModal({
  session,
  uiStyle,
}: {
  session: NonNullable<ModalsStateDto['psdImport']>
  uiStyle: DesktopUiThemeStyle
}) {
  const tabs = [
    ...(session.hasColorVariants ? [{ value: '0', label: session.colorModeTabTitle }] : []),
    { value: '1', label: 'A · 复合合并导入' },
    { value: '2', label: 'B · 自选图层合成' },
    ...(session.hasTopLevelSplitItems ? [{ value: '3', label: session.splitModeTabTitle }] : []),
  ]
  const modeVal = String(session.selectedModeIndex)

  const confirmKind =
    session.selectedModeIndex === 0 && session.hasColorVariants
      ? 'colorVariants'
      : session.selectedModeIndex === 2
      ? 'customLayers'
      : session.selectedModeIndex === 3
      ? 'splitBatch'
      : 'composite'

  return (
    <ModalShell
      open
      title={`PSD 导入助手 · ${session.sourceFileName}`}
      subtitle={session.headerSummary}
      widthClass="max-w-4xl"
      onClose={() => sendCmd('resolvePsdDialog', { kind: 'cancel' })}
      footer={
        <>
          <div className="mr-auto flex items-center gap-4">
            <ToggleRow
              label="保留 PSD 背景层"
              checked={session.includeBackground}
              onChange={(v) => sendCmd('updatePsdSession', { includeBackground: v })}
            />
            <ToggleRow
              label="1:1 原尺寸导入"
              checked={!!session.useOriginalSize}
              onChange={(v) => sendCmd('updatePsdSession', { useOriginalSize: v })}
            />
          </div>
          <button
            type="button"
            onClick={() => sendCmd('resolvePsdDialog', { kind: 'cancel' })}
            className="cursor-pointer rounded-lg px-4 py-1.5 text-xs font-medium"
            style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
          >
            取消
          </button>
          <button
            type="button"
            onClick={() => sendCmd('resolvePsdDialog', { kind: confirmKind })}
            className="cursor-pointer rounded-lg px-4 py-1.5 text-xs font-semibold"
            style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
          >
            {confirmKind === 'colorVariants'
              ? `导入已选 ${session.selectedVariantCount} 款配色`
              : confirmKind === 'splitBatch'
              ? `按组拆出已选 ${session.selectedSplitCount} 组`
              : confirmKind === 'customLayers'
              ? '合成所选图层并导入'
              : '合并整图导入'}
          </button>
        </>
      }
    >
      <div className="space-y-4">
        <SegmentedControl
          layoutId="psd-mode-tabs"
          uiStyle={uiStyle}
          value={tabs.some((t) => t.value === modeVal) ? modeVal : tabs[0].value}
          onChange={(v) => sendCmd('updatePsdSession', { selectedModeIndex: Number(v) })}
          options={tabs}
        />

        {session.selectedModeIndex === 0 && session.hasColorVariants && (
          <div className="space-y-3">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <div className="flex items-center gap-2">
                <span className="text-xs font-medium">{session.variantSelectionStatus}</span>
                <button
                  type="button"
                  onClick={() => sendCmd('updatePsdSession', { variantBatchOp: 'all' })}
                  className="cursor-pointer rounded-full px-2.5 py-0.5 text-[11px]"
                  style={{ background: 'var(--surface-muted)' }}
                >
                  全选
                </button>
                <button
                  type="button"
                  onClick={() => sendCmd('updatePsdSession', { variantBatchOp: 'invert' })}
                  className="cursor-pointer rounded-full px-2.5 py-0.5 text-[11px]"
                  style={{ background: 'var(--surface-muted)' }}
                >
                  反选
                </button>
              </div>
              <div className="w-60">
                <SegmentedControl<MultiColorOrderMode>
                  layoutId="psd-order-seg"
                  size="xs"
                  uiStyle={uiStyle}
                  value={session.orderMode}
                  onChange={(v) => sendCmd('updatePsdSession', { orderMode: v })}
                  options={[
                    { value: 'GROUPED_BLOCKS', label: '同色分块' },
                    { value: 'INTERLEAVED', label: '颜色交替' },
                  ]}
                />
              </div>
            </div>

            <div className="grid grid-cols-3 gap-2.5 sm:grid-cols-4 md:grid-cols-5">
              {session.variantCandidates.map((v) => (
                <button
                  key={v.layerId}
                  type="button"
                  onClick={() => sendCmd('updatePsdSession', { toggleVariantId: v.layerId })}
                  className="relative flex cursor-pointer flex-col items-center gap-1.5 rounded-xl p-2 text-center transition-colors"
                  style={{
                    background: 'var(--surface)',
                    border: v.isSelected ? '2px solid var(--accent)' : '1px solid var(--border-subtle)',
                  }}
                >
                  <div className="relative h-20 w-full overflow-hidden rounded-lg" style={{ background: 'var(--surface-muted)' }}>
                    {v.thumbUrl ? (
                      <img src={v.thumbUrl} alt={v.name} className="h-full w-full object-contain" />
                    ) : (
                      <div className="flex h-full w-full items-center justify-center">
                        <span className="h-7 w-7 rounded-full" style={{ background: v.swatchHex }} />
                      </div>
                    )}
                    {v.isSelected && (
                      <span
                        className="absolute top-1 right-1 flex h-5 w-5 items-center justify-center rounded-full"
                        style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
                      >
                        <Check className="h-3 w-3" />
                      </span>
                    )}
                  </div>
                  <div className="flex w-full items-center justify-center gap-1">
                    <span className="h-2.5 w-2.5 shrink-0 rounded-full" style={{ background: v.swatchHex }} />
                    <span className="truncate text-[11px] font-medium">{v.name}</span>
                  </div>
                </button>
              ))}
            </div>
          </div>
        )}

        {session.selectedModeIndex === 1 && (
          <div className="flex flex-col items-center gap-3 rounded-xl p-4" style={{ background: 'var(--surface-muted)' }}>
            {session.compositePreviewUrl ? (
              <img src={session.compositePreviewUrl} alt="PSD预览" className="max-h-72 rounded-lg object-contain shadow" />
            ) : (
              <div className="py-12 text-xs" style={{ color: 'var(--text-muted)' }}>正在合成预览图...</div>
            )}
            <div className="text-xs" style={{ color: 'var(--text-secondary)' }}>
              将按可见图层合成导入，若图中含多对眼珠将自动进入智能拆图确认
            </div>
          </div>
        )}

        {session.selectedModeIndex === 2 && (
          <div className="max-h-80 space-y-1.5 overflow-y-auto pr-1">
            {session.layerNodes.map((n) => (
              <div
                key={n.id}
                className="flex items-center justify-between gap-2 rounded-lg px-2.5 py-1.5"
                style={{
                  background: 'var(--surface)',
                  border: '1px solid var(--border-subtle)',
                  marginLeft: Math.min(48, n.indentPx),
                }}
              >
                <button
                  type="button"
                  onClick={() => sendCmd('updatePsdSession', { toggleLayerId: n.id })}
                  className="flex min-w-0 flex-1 cursor-pointer items-center gap-2 text-left"
                >
                  <span
                    className="flex h-4 w-4 shrink-0 items-center justify-center rounded border text-[10px]"
                    style={{
                      background: n.visible ? 'var(--accent)' : 'transparent',
                      color: 'var(--accent-fg)',
                      borderColor: 'var(--border-strong)',
                    }}
                  >
                    {n.visible ? '✓' : ''}
                  </span>
                  <span className="rounded px-1.5 py-0.2 text-[10px]" style={{ background: 'var(--surface-muted)' }}>
                    {n.kindBadge}
                  </span>
                  <span className="truncate text-xs font-medium">{n.name}</span>
                </button>
                <input
                  type="range"
                  className="lumi-range w-24 shrink-0"
                  min={0}
                  max={1}
                  step={0.05}
                  value={n.opacity}
                  onChange={(e) => sendCmd('updatePsdSession', { layerId: n.id, opacity: Number(e.target.value) })}
                />
              </div>
            ))}
          </div>
        )}

        {session.selectedModeIndex === 3 && (
          <div className="space-y-2">
            <div className="flex gap-2">
              <button
                type="button"
                onClick={() => sendCmd('updatePsdSession', { splitBatchOp: 'all' })}
                className="cursor-pointer rounded-full px-3 py-1 text-xs"
                style={{ background: 'var(--surface-muted)' }}
              >
                全选图层组
              </button>
              <button
                type="button"
                onClick={() => sendCmd('updatePsdSession', { splitBatchOp: 'none' })}
                className="cursor-pointer rounded-full px-3 py-1 text-xs"
                style={{ background: 'var(--surface-muted)' }}
              >
                清空选择
              </button>
            </div>
            <div className="grid max-h-72 grid-cols-2 gap-2 overflow-y-auto">
              {session.topLevelSplitItems.map((sp) => (
                <button
                  key={sp.id}
                  type="button"
                  onClick={() => sendCmd('updatePsdSession', { toggleSplitId: sp.id })}
                  className="flex cursor-pointer items-center gap-2 rounded-xl px-3 py-2 text-left"
                  style={{
                    background: 'var(--surface)',
                    border: sp.isSelectedForSplit ? '2px solid var(--accent)' : '1px solid var(--border-subtle)',
                  }}
                >
                  <Layers className="h-3.5 w-3.5 shrink-0" />
                  <span className="truncate text-xs font-medium">{sp.name}</span>
                </button>
              ))}
            </div>
          </div>
        )}
      </div>
    </ModalShell>
  )
}

function MultiEyeSplitModal({
  pending,
  uiStyle,
}: {
  pending: NonNullable<ModalsStateDto['multiEyeSplit']>
  uiStyle: DesktopUiThemeStyle
}) {
  return (
    <ModalShell
      open
      title={`多眼区智能拆分 · ${pending.sourceFileName}`}
      subtitle={pending.stepSubtitle}
      widthClass="max-w-4xl"
      onClose={() => sendCmd('resolveMultiEyeSplit', { kind: 'cancel' })}
      footer={
        <>
          <div className="mr-auto flex flex-wrap items-center gap-4">
            <ToggleRow
              label="自动抠除纯白底"
              checked={pending.autoStripWhiteBackground}
              onChange={(v) => sendCmd('updateMultiEyeSplit', { autoStripWhiteBackground: v })}
            />
            <ToggleRow
              label="1:1 原尺寸导入"
              checked={!!pending.useOriginalSize}
              onChange={(v) => sendCmd('updateMultiEyeSplit', { useOriginalSize: v })}
            />
          </div>
          {pending.canImportUnsplit && (
            <button
              type="button"
              onClick={() => sendCmd('resolveMultiEyeSplit', { kind: 'unsplit' })}
              className="cursor-pointer rounded-lg px-3 py-1.5 text-xs font-medium"
              style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
            >
              整图直接导入
            </button>
          )}
          <button
            type="button"
            onClick={() => sendCmd('resolveMultiEyeSplit', { kind: 'cancel' })}
            className="cursor-pointer rounded-lg px-3 py-1.5 text-xs font-medium"
            style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
          >
            取消
          </button>
          {pending.hasPairGroups && (
            <button
              type="button"
              disabled={!pending.canConfirmPairs}
              onClick={() => sendCmd('resolveMultiEyeSplit', { kind: 'pairs' })}
              className="cursor-pointer rounded-lg px-4 py-1.5 text-xs font-semibold disabled:opacity-40"
              style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
            >
              {pending.primaryPairConfirmText}
            </button>
          )}
        </>
      }
    >
      <div className="space-y-4">
        {pending.dpiSummary && (
          <div
            className="font-mono-num flex items-center justify-between rounded-xl px-3 py-2 text-[11px]"
            style={{ background: 'var(--surface-muted)', color: 'var(--text-secondary)' }}
          >
            <span>分辨率识别：{pending.dpiSummary}</span>
            <span>{pending.useOriginalSize ? '当前：各眼珠按原图真实毫米 1:1 导入' : '当前：导入后统一设定目标尺寸'}</span>
          </div>
        )}
        {pending.previewImageUrl && (
          <div className="flex justify-center rounded-xl p-2" style={{ background: '#1c2028' }}>
            <img src={pending.previewImageUrl} alt="拆图预览" className="max-h-56 rounded-lg object-contain" />
          </div>
        )}

        {pending.hasPairGroups && (
          <div className="space-y-2">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <span className="text-xs font-semibold">识别到的对眼组合 ({pending.selectedPairCount}/{pending.pairCandidates.length})</span>
              <div className="flex gap-1.5">
                <button
                  type="button"
                  onClick={() => sendCmd('updateMultiEyeSplit', { pairBatchOp: 'recommended' })}
                  className="cursor-pointer rounded-full px-2.5 py-0.5 text-[11px]"
                  style={{ background: 'var(--surface-muted)' }}
                >
                  仅选推荐
                </button>
                <button
                  type="button"
                  onClick={() => sendCmd('updateMultiEyeSplit', { pairBatchOp: 'all' })}
                  className="cursor-pointer rounded-full px-2.5 py-0.5 text-[11px]"
                  style={{ background: 'var(--surface-muted)' }}
                >
                  全选
                </button>
                <button
                  type="button"
                  onClick={() => sendCmd('updateMultiEyeSplit', { pairBatchOp: 'clear' })}
                  className="cursor-pointer rounded-full px-2.5 py-0.5 text-[11px]"
                  style={{ background: 'var(--surface-muted)' }}
                >
                  清空
                </button>
              </div>
            </div>
            <div className="grid max-h-52 grid-cols-2 gap-2 overflow-y-auto sm:grid-cols-3">
              {pending.pairCandidates.map((pair) => (
                <button
                  key={pair.pairIndex}
                  type="button"
                  onClick={() => sendCmd('updateMultiEyeSplit', { togglePairIndex: pair.pairIndex })}
                  className="flex cursor-pointer items-center gap-2 rounded-xl p-2 text-left transition-colors"
                  style={{
                    background: 'var(--surface)',
                    border: pair.isSelected ? '2px solid var(--accent)' : '1px solid var(--border-subtle)',
                  }}
                >
                  <div className="flex shrink-0 -space-x-2">
                    {pair.leftThumbUrl && <img src={pair.leftThumbUrl} className="h-9 w-9 rounded-full border border-white/40 object-cover" />}
                    {pair.rightThumbUrl && <img src={pair.rightThumbUrl} className="h-9 w-9 rounded-full border border-white/40 object-cover" />}
                  </div>
                  <div className="min-w-0 flex-1">
                    <div className="flex items-center gap-1.5">
                      <span className="truncate text-[11.5px] font-semibold">{pair.title}</span>
                      {(pair.colorFamilyIndex ?? 0) > 0 && pair.colorFamilyLabel && (
                        <span
                          className="inline-flex shrink-0 items-center gap-1 rounded px-1.5 py-0.5 text-[9.5px] font-semibold"
                          style={{
                            background: 'var(--surface-muted)',
                            color: 'var(--text-primary)',
                            border: '1px solid var(--border-subtle)',
                          }}
                        >
                          <span
                            className="h-2 w-2 rounded-full"
                            style={{ background: pair.swatchHex || 'var(--accent)' }}
                          />
                          {pair.colorFamilyLabel}
                        </span>
                      )}
                    </div>
                    <div className="truncate text-[10px]" style={{ color: 'var(--text-muted)' }}>
                      {pair.subtitle}
                    </div>
                  </div>
                </button>
              ))}
            </div>
          </div>
        )}

        <div className="pt-1" style={{ borderTop: '1px solid var(--border-subtle)' }}>
          <button
            type="button"
            onClick={() => sendCmd('updateMultiEyeSplit', { isSingleModeExpanded: !pending.isSingleModeExpanded })}
            className="cursor-pointer text-xs font-medium hover:underline"
            style={{ color: 'var(--accent)' }}
          >
            {pending.isSingleModeExpanded ? '收起单颗区域筛选' : '展开单颗区域筛选（单选导入 / 手动配对）'}
          </button>

          {pending.isSingleModeExpanded && (
            <div className="mt-2.5 space-y-2.5">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <div className="flex gap-1.5">
                  <button
                    type="button"
                    onClick={() => sendCmd('updateMultiEyeSplit', { singleBatchOp: 'pairReps' })}
                    className="cursor-pointer rounded-full px-2.5 py-0.5 text-[11px]"
                    style={{ background: 'var(--surface-muted)' }}
                  >
                    每对代表
                  </button>
                  <button
                    type="button"
                    onClick={() => sendCmd('updateMultiEyeSplit', { singleBatchOp: 'recommended' })}
                    className="cursor-pointer rounded-full px-2.5 py-0.5 text-[11px]"
                    style={{ background: 'var(--surface-muted)' }}
                  >
                    推荐区域
                  </button>
                  <button
                    type="button"
                    onClick={() => sendCmd('updateMultiEyeSplit', { singleBatchOp: 'all' })}
                    className="cursor-pointer rounded-full px-2.5 py-0.5 text-[11px]"
                    style={{ background: 'var(--surface-muted)' }}
                  >
                    全选
                  </button>
                  <button
                    type="button"
                    onClick={() => sendCmd('updateMultiEyeSplit', { singleBatchOp: 'clear' })}
                    className="cursor-pointer rounded-full px-2.5 py-0.5 text-[11px]"
                    style={{ background: 'var(--surface-muted)' }}
                  >
                    清空
                  </button>
                </div>
                <div className="flex gap-2">
                  {pending.canManualPairFromSingles && (
                    <button
                      type="button"
                      onClick={() => sendCmd('resolveMultiEyeSplit', { kind: 'manualPairs' })}
                      className="cursor-pointer rounded-lg px-3 py-1 text-xs font-medium"
                      style={{ background: 'var(--accent-soft)', color: 'var(--accent-soft-fg)' }}
                    >
                      {pending.manualPairConfirmText}
                    </button>
                  )}
                  <button
                    type="button"
                    disabled={!pending.canConfirmSingles}
                    onClick={() => sendCmd('resolveMultiEyeSplit', { kind: 'singles' })}
                    className="cursor-pointer rounded-lg px-3 py-1 text-xs font-semibold disabled:opacity-40"
                    style={{ background: 'var(--surface-active)', color: 'var(--surface-active-fg)' }}
                  >
                    {pending.primarySingleConfirmText}
                  </button>
                </div>
              </div>
              <div className="grid max-h-48 grid-cols-3 gap-2 overflow-y-auto sm:grid-cols-5">
                {pending.candidates.map((c) => (
                  <button
                    key={c.index}
                    type="button"
                    onClick={() => sendCmd('updateMultiEyeSplit', { toggleCandidateIndex: c.index })}
                    className="flex cursor-pointer flex-col items-center gap-1 rounded-xl p-1.5 text-center"
                    style={{
                      background: 'var(--surface)',
                      border: c.isSelected ? '2px solid var(--accent)' : '1px solid var(--border-subtle)',
                    }}
                  >
                    {c.thumbUrl && <img src={c.thumbUrl} className="h-12 w-12 rounded-lg object-contain" />}
                    <span className="truncate text-[10.5px] font-medium">{c.title}</span>
                  </button>
                ))}
              </div>
            </div>
          )}
        </div>
      </div>
    </ModalShell>
  )
}

function QuickImportModal({
  draft,
  catalog,
  uiStyle,
}: {
  draft: NonNullable<ModalsStateDto['quickImport']>
  catalog: StudioCatalog
  uiStyle: DesktopUiThemeStyle
}) {
  const [useOriginalSize, setUseOriginalSize] = useState(!!draft.useOriginalSize)
  const [diameterMm, setDiameterMm] = useState(draft.diameterMm)
  const [unitMode, setUnitMode] = useState<LayoutUnitMode>(draft.unitMode)
  const [fillStrategy, setFillStrategy] = useState<FillStrategy>(draft.fillStrategy)
  const [desiredCount, setDesiredCount] = useState(draft.desiredCount)
  const [hGap, setHGap] = useState(draft.horizontalGapMm)
  const [vGap, setVGap] = useState(draft.verticalGapMm)

  return (
    <ModalShell
      open
      title="快速导入规格确认"
      subtitle={draft.headerText}
      widthClass="max-w-lg"
      onClose={() => sendCmd('resolveQuickImport', { confirm: false })}
      footer={
        <>
          <button
            type="button"
            onClick={() => sendCmd('resolveQuickImport', { confirm: false })}
            className="cursor-pointer rounded-lg px-3.5 py-1.5 text-xs font-medium"
            style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
          >
            按默认跳过
          </button>
          <button
            type="button"
            onClick={() =>
              sendCmd('resolveQuickImport', {
                confirm: true,
                useOriginalSize,
                diameterMm,
                unitMode,
                fillStrategy,
                desiredCount,
                horizontalGapMm: hGap,
                verticalGapMm: vGap,
              })
            }
            className="cursor-pointer rounded-lg px-4 py-1.5 text-xs font-semibold"
            style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
          >
            应用并智能排版
          </button>
        </>
      }
    >
      <div className="space-y-3.5">
        <div className="flex items-center justify-between gap-3 rounded-xl p-2.5" style={{ background: 'var(--surface-muted)' }}>
          <div className="flex items-center gap-3">
            {draft.previewImageUrl && (
              <img src={draft.previewImageUrl} className="h-14 w-14 rounded-full object-cover" />
            )}
            <div>
              <div className="text-xs font-semibold">{draft.assetName}</div>
              <div className="font-mono-num mt-0.5 text-[11px]" style={{ color: 'var(--text-muted)' }}>
                {useOriginalSize
                  ? `原尺寸 1:1 · ${draft.nativeSizeSummary ?? ''}`
                  : `当前设定高度 ${diameterMm.toFixed(1)}mm`}
              </div>
            </div>
          </div>
          <button
            type="button"
            onClick={() => setUseOriginalSize((v) => !v)}
            className="cursor-pointer rounded-lg px-2.5 py-1 text-[11px] font-semibold"
            style={{
              background: useOriginalSize ? 'var(--accent)' : 'var(--surface)',
              color: useOriginalSize ? 'var(--accent-fg)' : 'var(--text-primary)',
              border: '1px solid var(--border-subtle)',
            }}
          >
            {useOriginalSize ? '✓ 已按原尺寸 1:1' : `用原尺寸 (${draft.nativeSizeSummary ?? '1:1'})`}
          </button>
        </div>

        <div className={`space-y-2 ${useOriginalSize ? 'pointer-events-none opacity-45' : ''}`}>
          <div className="flex items-center justify-between text-xs font-medium">
            <span>眼柄高度（眼底直径） 仅供参考</span>
            <input
              type="number"
              min={1}
              max={200}
              step={0.5}
              value={diameterMm}
              onChange={(e) => setDiameterMm(Math.min(200, Math.max(1, Number(e.target.value) || 14)))}
              className="font-mono-num w-20 rounded-lg px-2 py-1 text-right text-xs"
              style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
            />
          </div>
          <input
            type="range"
            className="lumi-range w-full"
            min={3}
            max={18}
            step={1}
            value={Math.min(18, Math.max(3, diameterMm))}
            onChange={(e) => setDiameterMm(Number(e.target.value))}
          />
          <div className="flex flex-wrap gap-1">
            {catalog.eyeSizePresets.map((p) => (
              <button
                key={p.diameterMm}
                type="button"
                onClick={() => setDiameterMm(p.diameterMm)}
                className="font-mono-num cursor-pointer rounded-full px-2 py-0.5 text-[10.5px]"
                style={{
                  background: Math.abs(diameterMm - p.diameterMm) < 0.05 ? 'var(--accent)' : 'var(--surface-muted)',
                  color: Math.abs(diameterMm - p.diameterMm) < 0.05 ? 'var(--accent-fg)' : 'var(--text-secondary)',
                }}
              >
                {p.label}
              </button>
            ))}
          </div>
        </div>

        <SegmentedControl<LayoutUnitMode>
          layoutId="qi-unit"
          size="xs"
          uiStyle={uiStyle}
          value={unitMode}
          onChange={setUnitMode}
          options={[
            { value: 'PAIR', label: '左右对眼成对排布' },
            { value: 'SINGLE', label: '单颗独立排布' },
          ]}
        />

        <SegmentedControl<FillStrategy>
          layoutId="qi-fill"
          size="xs"
          uiStyle={uiStyle}
          value={fillStrategy}
          onChange={setFillStrategy}
          options={[
            { value: 'AUTO_FILL_SINGLE', label: '铺满整页（推荐）' },
            { value: 'MIXED_BATCH', label: '指定数量混排' },
          ]}
        />

        {fillStrategy === 'MIXED_BATCH' && (
          <NumericSliderRow label="生成组数" value={desiredCount} min={1} max={60} step={1} decimals={0} onChange={(v) => setDesiredCount(Math.round(v))} />
        )}
        <NumericSliderRow label="横向间距" value={hGap} min={0} max={25} step={0.5} onChange={setHGap} />
        <NumericSliderRow label="纵向行距" value={vGap} min={0} max={25} step={0.5} onChange={setVGap} />
      </div>
    </ModalShell>
  )
}

function BatchResizeModal({
  data,
  catalog,
  uiStyle,
}: {
  data: NonNullable<ModalsStateDto['batchResize']>
  catalog: StudioCatalog
  uiStyle: DesktopUiThemeStyle
}) {
  const [mm, setMm] = useState(data.initialDiameterMm)
  return (
    <ModalShell
      open
      title="统一全页眼珠尺寸"
      subtitle={`将重新校准全部 ${data.assetCount} 组眼珠的眼柄高度（快捷 3~18mm，手动最高支持 100mm）`}
      widthClass="max-w-md"
      onClose={() => sendCmd('resolveBatchResize', { confirm: false })}
      footer={
        <>
          <button
            type="button"
            onClick={() => {
              sendCmd('restoreAllOriginalSizes')
              sendCmd('resolveBatchResize', { confirm: false })
            }}
            className="mr-auto cursor-pointer rounded-lg px-3 py-1.5 text-xs font-medium"
            style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
          >
            恢复各自原图 1:1 尺寸
          </button>
          <button
            type="button"
            onClick={() => sendCmd('resolveBatchResize', { confirm: false })}
            className="cursor-pointer rounded-lg px-3.5 py-1.5 text-xs font-medium"
            style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
          >
            取消
          </button>
          <button
            type="button"
            onClick={() => sendCmd('resolveBatchResize', { confirm: true, diameterMm: mm })}
            className="cursor-pointer rounded-lg px-4 py-1.5 text-xs font-semibold"
            style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
          >
            确认统一重排
          </button>
        </>
      }
    >
      <div className="space-y-3">
        <div className="flex items-center justify-between text-xs font-medium">
          <span>眼柄高度（眼底直径） 仅供参考</span>
          <input
            type="number"
            min={3}
            max={100}
            step={0.5}
            value={mm}
            onChange={(e) => setMm(Math.min(100, Math.max(3, Number(e.target.value) || 14)))}
            className="font-mono-num w-20 rounded-lg px-2 py-1 text-right text-xs"
            style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
          />
        </div>
        <input
          type="range"
          className="lumi-range w-full"
          min={3}
          max={18}
          step={1}
          value={Math.min(18, Math.max(3, mm))}
          onChange={(e) => setMm(Number(e.target.value))}
        />
        <div className="flex flex-wrap gap-1">
          {catalog.eyeSizePresets.map((p) => (
            <button
              key={p.diameterMm}
              type="button"
              onClick={() => setMm(p.diameterMm)}
              className="font-mono-num cursor-pointer rounded-full px-2 py-0.5 text-[10.5px]"
              style={{
                background: Math.abs(mm - p.diameterMm) < 0.05 ? 'var(--accent)' : 'var(--surface-muted)',
                color: Math.abs(mm - p.diameterMm) < 0.05 ? 'var(--accent-fg)' : 'var(--text-secondary)',
              }}
            >
              {p.label}
            </button>
          ))}
        </div>
      </div>
    </ModalShell>
  )
}

function AssetEditFissionModal({
  data,
  catalog,
  uiStyle,
}: {
  data: AssetEditDto
  catalog: StudioCatalog
  uiStyle: DesktopUiThemeStyle
}) {
  const [form, setForm] = useState(data)
  const [useCurated, setUseCurated] = useState(true)
  const [variantCount, setVariantCount] = useState(6)

  useEffect(() => {
    setForm(data)
  }, [data])

  const previewUrl =
    `/api/asset-edit-preview?assetId=${encodeURIComponent(form.assetId)}` +
    `&circularCrop=${form.circularCrop}` +
    `&removeBg=${form.removeBgEnabled}` +
    `&threshold=${form.bgThreshold.toFixed(2)}` +
    `&feather=${form.bgFeather.toFixed(2)}` +
    `&hue=${form.hueShiftDeg.toFixed(1)}` +
    `&sat=${form.saturation.toFixed(2)}` +
    `&bri=${form.brightness.toFixed(2)}` +
    `&con=${form.contrast.toFixed(2)}` +
    `&overlayId=${encodeURIComponent(form.overlayId)}` +
    `&overlayOpacity=${form.overlayOpacity.toFixed(2)}`

  return (
    <ModalShell
      open
      title={`调色 · 去白底 · 多色裂变 — ${form.name} (${form.code})`}
      widthClass="max-w-3xl"
      onClose={() => sendCmd('resolveAssetEdit', { action: 'cancel' })}
      footer={
        <>
          <button
            type="button"
            onClick={() =>
              setForm({
                ...form,
                circularCrop: false,
                removeBgEnabled: false,
                bgThreshold: 0.9,
                bgFeather: 0.08,
                hueShiftDeg: 0,
                saturation: 1,
                brightness: 0,
                contrast: 1,
                overlayId: '',
                overlayOpacity: 0.85,
              })
            }
            className="mr-auto cursor-pointer rounded-lg px-3 py-1.5 text-xs"
            style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
          >
            重置调色
          </button>
          <button
            type="button"
            onClick={() => sendCmd('resolveAssetEdit', { action: 'cancel' })}
            className="cursor-pointer rounded-lg px-3.5 py-1.5 text-xs font-medium"
            style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
          >
            取消
          </button>
          <button
            type="button"
            onClick={() => sendCmd('resolveAssetEdit', { action: 'save', ...form })}
            className="cursor-pointer rounded-lg px-4 py-1.5 text-xs font-semibold"
            style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
          >
            保存效果并更新画布
          </button>
        </>
      }
    >
      <div className="grid grid-cols-1 gap-4 md:grid-cols-[240px_1fr]">
        <div className="space-y-3">
          <div
            className="flex aspect-square items-center justify-center rounded-2xl p-4"
            style={{
              backgroundImage: 'repeating-conic-gradient(#e2e6ee 0% 25%, #ffffff 0% 50%)',
              backgroundSize: '20px 20px',
              border: '1px solid var(--border-subtle)',
            }}
          >
            <img src={previewUrl} alt="实时预览" className="max-h-full max-w-full object-contain" />
          </div>

          <div className="space-y-2 rounded-xl p-3" style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}>
            <div className="flex items-center gap-1.5 text-xs font-semibold">
              <Sparkles className="h-3.5 w-3.5" style={{ color: 'var(--accent)' }} />
              <span>一稿多色智能裂变</span>
            </div>
            <SegmentedControl
              layoutId="fission-mode-seg"
              size="xs"
              uiStyle={uiStyle}
              value={useCurated ? 'curated' : 'custom'}
              onChange={(v) => setUseCurated(v === 'curated')}
              options={[
                { value: 'curated', label: '精选BJD套色' },
                { value: 'custom', label: '均匀彩虹渐变' },
              ]}
            />
            {!useCurated && (
              <NumericSliderRow label="衍生色数" value={variantCount} min={2} max={12} step={1} decimals={0} onChange={(v) => setVariantCount(Math.round(v))} />
            )}
            <button
              type="button"
              onClick={() =>
                sendCmd('resolveAssetEdit', {
                  action: 'fission',
                  ...form,
                  useCuratedPalette: useCurated,
                  variantCount,
                })
              }
              className="w-full cursor-pointer rounded-lg py-1.5 text-xs font-semibold"
              style={{ background: 'var(--surface-active)', color: 'var(--surface-active-fg)' }}
            >
              一键裂变生成色号
            </button>
          </div>
        </div>

        <div className="space-y-3">
          <ToggleRow label="圆形边缘裁剪（仅保留正圆瞳面）" checked={form.circularCrop} onChange={(v) => setForm({ ...form, circularCrop: v })} />
          <ToggleRow label="自动抠除纯白底" checked={form.removeBgEnabled} onChange={(v) => setForm({ ...form, removeBgEnabled: v })} />
          {form.removeBgEnabled && (
            <>
              <NumericSliderRow label="白底阈值" value={form.bgThreshold} min={0.65} max={0.99} step={0.01} decimals={2} onChange={(v) => setForm({ ...form, bgThreshold: v })} />
              <NumericSliderRow label="边缘羽化" value={form.bgFeather} min={0.01} max={0.25} step={0.01} decimals={2} onChange={(v) => setForm({ ...form, bgFeather: v })} />
            </>
          )}
          <NumericSliderRow label="色相偏移" value={form.hueShiftDeg} min={-180} max={180} step={2} decimals={0} onChange={(v) => setForm({ ...form, hueShiftDeg: v })} />
          <NumericSliderRow label="饱和度" value={form.saturation} min={0} max={2} step={0.02} decimals={2} onChange={(v) => setForm({ ...form, saturation: v })} />
          <NumericSliderRow label="明度调整" value={form.brightness} min={-0.45} max={0.45} step={0.02} decimals={2} onChange={(v) => setForm({ ...form, brightness: v })} />
          <NumericSliderRow label="对比度" value={form.contrast} min={0.5} max={1.8} step={0.02} decimals={2} onChange={(v) => setForm({ ...form, contrast: v })} />

          <div className="space-y-2 pt-2" style={{ borderTop: '1px solid var(--border-subtle)' }}>
            <div className="text-xs font-medium">高光素材叠加</div>
            <select
              value={form.overlayId}
              onChange={(e) => setForm({ ...form, overlayId: e.target.value })}
              className="w-full rounded-lg px-2.5 py-1.5 text-xs outline-none"
              style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
            >
              {catalog.highlightOverlays.map((o) => (
                <option key={o.value} value={o.value}>
                  {o.label}
                </option>
              ))}
            </select>
            {form.overlayId && (
              <NumericSliderRow label="高光透明" value={form.overlayOpacity} min={0.05} max={1} step={0.05} decimals={2} onChange={(v) => setForm({ ...form, overlayOpacity: v })} />
            )}
          </div>
        </div>
      </div>
    </ModalShell>
  )
}

function ExportCompleteModal({
  data,
}: {
  data: NonNullable<ModalsStateDto['exportComplete']>
  uiStyle: DesktopUiThemeStyle
}) {
  const defaultBase =
    data.suggestedBaseName ||
    data.filePath
      .split(/[\\/]/)
      .pop()
      ?.replace(/\.[^.]+$/, '') ||
    'LumiIris'
  const ext = data.extension || (data.filePath.match(/\.[^.]+$/)?.[0] ?? '.png')
  const [fileName, setFileName] = useState(defaultBase)

  useEffect(() => {
    setFileName(defaultBase)
  }, [data.filePath, defaultBase])

  return (
    <ModalShell
      open
      title={data.title}
      subtitle="1:1 物理尺寸与导出像素已精准校验"
      widthClass="max-w-lg"
      onClose={() => sendCmd('exportAction', { action: 'close' })}
      footer={
        <button
          type="button"
          onClick={() => sendCmd('exportAction', { action: 'close' })}
          className="cursor-pointer rounded-lg px-4 py-1.5 text-xs font-medium"
          style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
        >
          完成关闭
        </button>
      }
    >
      <div className="space-y-3">
        <div
          className="space-y-2 rounded-xl p-3"
          style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
        >
          <div className="space-y-1">
            <label className="text-[11px] font-medium" style={{ color: 'var(--text-secondary)' }}>
              导出文件名（保存前可随时改名）
            </label>
            <div className="flex items-center gap-1.5">
              <input
                type="text"
                value={fileName}
                onChange={(e) => setFileName(e.target.value)}
                className="h-8 min-w-0 flex-1 rounded-lg px-2.5 text-xs font-semibold outline-none"
                style={{
                  background: 'var(--surface)',
                  border: '1px solid var(--border-strong)',
                  color: 'var(--text-primary)',
                }}
              />
              <span
                className="font-mono-num shrink-0 rounded-lg px-2 py-1.5 text-xs font-semibold"
                style={{ background: 'var(--surface)', color: 'var(--text-secondary)', border: '1px solid var(--border-subtle)' }}
              >
                {ext}
              </span>
            </div>
          </div>

          {data.targetExportDirectory && (
            <div className="flex items-center justify-between gap-2 pt-1" style={{ borderTop: '1px solid var(--border-subtle)' }}>
              <div className="min-w-0 flex-1">
                <div className="text-[10.5px]" style={{ color: 'var(--text-muted)' }}>
                  目标导出位置
                </div>
                <div
                  className="font-mono-num truncate text-[11px]"
                  style={{ color: 'var(--text-secondary)' }}
                  title={data.targetExportDirectory}
                >
                  {data.targetExportDirectory}
                </div>
              </div>
              <button
                type="button"
                onClick={() => sendCmd('exportAction', { action: 'pickDir' })}
                className="shrink-0 cursor-pointer rounded-md px-2 py-1 text-[11px] font-medium"
                style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)', color: 'var(--accent)' }}
              >
                换位置
              </button>
            </div>
          )}
        </div>

        <div className="grid grid-cols-2 gap-2">
          <button
            type="button"
            onClick={() => sendCmd('exportAction', { action: 'open' })}
            className="flex cursor-pointer items-center justify-center gap-1.5 rounded-lg px-3 py-2 text-xs font-medium"
            style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
          >
            <ExternalLink className="h-3.5 w-3.5" />
            <span>立即打开查看</span>
          </button>
          <button
            type="button"
            onClick={() => sendCmd('exportAction', { action: 'reveal' })}
            className="flex cursor-pointer items-center justify-center gap-1.5 rounded-lg px-3 py-2 text-xs font-medium"
            style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
          >
            <FolderOpen className="h-3.5 w-3.5" />
            <span>查看缓存文件</span>
          </button>
          <button
            type="button"
            onClick={() => sendCmd('exportAction', { action: 'saveDefault', fileName })}
            className="flex cursor-pointer items-center justify-center gap-1.5 rounded-lg px-3 py-2 text-xs font-semibold"
            style={{ background: 'var(--surface-active)', color: 'var(--surface-active-fg)' }}
          >
            <Cloud className="h-3.5 w-3.5" />
            <span>存入导出文件夹</span>
          </button>
          <button
            type="button"
            onClick={() => sendCmd('exportAction', { action: 'saveAs', fileName })}
            className="flex cursor-pointer items-center justify-center gap-1.5 rounded-lg px-3 py-2 text-xs font-semibold"
            style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
          >
            <Save className="h-3.5 w-3.5" />
            <span>另存为指定位置...</span>
          </button>
        </div>
      </div>
    </ModalShell>
  )
}

function EyeLibraryModal({
  workspace,
  onClose,
}: {
  workspace: WorkspaceStateDto
  onClose: () => void
}) {
  const entries = workspace.libraryEntries ?? []
  const [query, setQuery] = useState('')
  const [activeGroup, setActiveGroup] = useState<string>('ALL')
  const [selectedIds, setSelectedIds] = useState<string[]>([])
  const [editingEntryId, setEditingEntryId] = useState<string | null>(null)
  const [editingEntryName, setEditingEntryName] = useState('')
  const [renamingGroup, setRenamingGroup] = useState(false)
  const [groupDraftName, setGroupDraftName] = useState('')
  const [confirmDeleteGroup, setConfirmDeleteGroup] = useState(false)
  const [confirmDeleteSelected, setConfirmDeleteSelected] = useState(false)

  const groups = useMemo(() => {
    const map = new Map<string, number>()
    for (const e of entries) {
      const g = e.groupName || '默认眼珠库'
      map.set(g, (map.get(g) ?? 0) + 1)
    }
    return Array.from(map.entries()).map(([name, count]) => ({ name, count }))
  }, [entries])

  useEffect(() => {
    if (activeGroup !== 'ALL' && !groups.some((g) => g.name === activeGroup)) {
      setActiveGroup('ALL')
      setRenamingGroup(false)
      setConfirmDeleteGroup(false)
    }
  }, [groups, activeGroup])

  useEffect(() => {
    setSelectedIds((prev) => prev.filter((id) => entries.some((e) => e.id === id)))
  }, [entries])

  useEffect(() => {
    setConfirmDeleteSelected(false)
  }, [selectedIds.length])

  const filtered = useMemo(() => {
    const q = query.trim().toLowerCase()
    return entries.filter((e) => {
      if (activeGroup !== 'ALL' && (e.groupName || '默认眼珠库') !== activeGroup) return false
      if (!q) return true
      return (
        e.name.toLowerCase().includes(q) ||
        e.code.toLowerCase().includes(q) ||
        (e.groupName || '').toLowerCase().includes(q)
      )
    })
  }, [entries, activeGroup, query])

  const toggleSelect = (id: string) => {
    setSelectedIds((prev) => (prev.includes(id) ? prev.filter((x) => x !== id) : [...prev, id]))
  }

  const allFilteredSelected =
    filtered.length > 0 && filtered.every((e) => selectedIds.includes(e.id))

  const toggleSelectAllFiltered = () => {
    if (allFilteredSelected) {
      const filteredSet = new Set(filtered.map((e) => e.id))
      setSelectedIds((prev) => prev.filter((id) => !filteredSet.has(id)))
    } else {
      const merged = new Set(selectedIds)
      for (const e of filtered) merged.add(e.id)
      setSelectedIds(Array.from(merged))
    }
  }

  const commitEntryRename = () => {
    if (!editingEntryId) return
    const trimmed = editingEntryName.trim()
    if (trimmed) {
      sendCmd('renameLibraryEntry', { entryId: editingEntryId, name: trimmed })
    }
    setEditingEntryId(null)
  }

  const commitGroupRename = () => {
    if (activeGroup === 'ALL') return
    const trimmed = groupDraftName.trim()
    if (trimmed && trimmed !== activeGroup) {
      sendCmd('renameLibraryGroup', { oldGroupName: activeGroup, newGroupName: trimmed })
      setActiveGroup(trimmed)
    }
    setRenamingGroup(false)
  }

  return (
    <ModalShell
      open
      title="眼珠库"
      subtitle={`共 ${entries.length} 款已保存眼珠`}
      widthClass="max-w-3xl"
      onClose={onClose}
      footer={
        <div className="flex w-full items-center justify-between gap-2">
          <div className="text-[11px]" style={{ color: 'var(--text-muted)' }}>
            {selectedIds.length > 0 ? `已选 ${selectedIds.length} 款` : ''}
          </div>
          <div className="flex items-center gap-2">
            {selectedIds.length > 0 && (
              <button
                type="button"
                onClick={() => {
                  sendCmd('importLibraryEntries', { entryIds: selectedIds })
                  onClose()
                }}
                className="flex cursor-pointer items-center gap-1.5 rounded-lg px-4 py-1.5 text-xs font-semibold hover:opacity-90"
                style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
              >
                <Download className="h-3.5 w-3.5" />
                <span>导入所选 ({selectedIds.length} 款)</span>
              </button>
            )}
            <button
              type="button"
              onClick={onClose}
              className="cursor-pointer rounded-lg px-4 py-1.5 text-xs font-medium"
              style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
            >
              关闭
            </button>
          </div>
        </div>
      }
    >
      <div className="space-y-3">
        {/* Top Search & Action Bar */}
        <div className="flex flex-wrap items-center gap-2">
          <div
            className="flex min-w-[180px] flex-1 items-center gap-2 rounded-lg px-2.5 py-1.5"
            style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
          >
            <Search className="h-3.5 w-3.5 shrink-0" style={{ color: 'var(--text-muted)' }} />
            <input
              type="text"
              value={query}
              onChange={(e) => setQuery(e.target.value)}
              placeholder="搜索名称、色号或分组"
              className="w-full bg-transparent text-xs outline-none"
              style={{ color: 'var(--text-primary)' }}
            />
            {query && (
              <button
                type="button"
                aria-label="清空搜索"
                onClick={() => setQuery('')}
                className="cursor-pointer rounded p-0.5 hover:bg-black/10"
                style={{ color: 'var(--text-muted)' }}
              >
                <X className="h-3 w-3" />
              </button>
            )}
          </div>
          {filtered.length > 0 && (
            <button
              type="button"
              onClick={toggleSelectAllFiltered}
              className="flex cursor-pointer items-center gap-1.5 rounded-lg px-2.5 py-1.5 text-xs font-medium transition-colors hover:opacity-85"
              style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
            >
              {allFilteredSelected ? (
                <CheckSquare className="h-3.5 w-3.5" style={{ color: 'var(--accent)' }} />
              ) : (
                <Square className="h-3.5 w-3.5" style={{ color: 'var(--text-muted)' }} />
              )}
              <span>{allFilteredSelected ? '取消全选' : `全选 (${filtered.length})`}</span>
            </button>
          )}
          {selectedIds.length > 0 &&
            (confirmDeleteSelected ? (
              <div className="flex items-center gap-1">
                <button
                  type="button"
                  onClick={() => {
                    sendCmd('deleteLibraryEntries', { entryIds: selectedIds })
                    setSelectedIds([])
                    setConfirmDeleteSelected(false)
                  }}
                  className="flex cursor-pointer items-center gap-1 rounded-lg bg-red-500 px-2.5 py-1.5 text-xs font-semibold text-white"
                >
                  <Trash2 className="h-3.5 w-3.5" />
                  <span>确认删除 ({selectedIds.length})</span>
                </button>
                <button
                  type="button"
                  onClick={() => setConfirmDeleteSelected(false)}
                  className="cursor-pointer rounded-lg px-2 py-1.5 text-xs font-medium"
                  style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
                >
                  取消
                </button>
              </div>
            ) : (
              <button
                type="button"
                onClick={() => setConfirmDeleteSelected(true)}
                className="flex cursor-pointer items-center gap-1 rounded-lg px-2.5 py-1.5 text-xs font-medium text-red-500 transition-colors hover:bg-red-500/10"
                style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
              >
                <Trash2 className="h-3.5 w-3.5" />
                <span>删除所选 ({selectedIds.length})</span>
              </button>
            ))}
          <button
            type="button"
            disabled={!workspace.hasAssets}
            onClick={() => sendCmd('saveAllToLibrary')}
            className="flex cursor-pointer items-center gap-1.5 rounded-lg px-3 py-1.5 text-xs font-semibold hover:opacity-90 disabled:opacity-40"
            style={{ background: 'var(--accent-soft)', color: 'var(--accent-soft-fg)' }}
          >
            <BookmarkPlus className="h-3.5 w-3.5" />
            <span>当前画布存库</span>
          </button>
        </div>

        {/* Group Filter Pills */}
        {groups.length > 0 && (
          <div className="flex flex-wrap items-center gap-1.5">
            <button
              type="button"
              onClick={() => {
                setActiveGroup('ALL')
                setRenamingGroup(false)
                setConfirmDeleteGroup(false)
              }}
              className="cursor-pointer rounded-full px-2.5 py-1 text-[11px] font-medium transition-colors"
              style={{
                background: activeGroup === 'ALL' ? 'var(--accent)' : 'var(--surface-muted)',
                color: activeGroup === 'ALL' ? 'var(--accent-fg)' : 'var(--text-secondary)',
                border: activeGroup === 'ALL' ? 'none' : '1px solid var(--border-subtle)',
              }}
            >
              全部 ({entries.length})
            </button>
            {groups.map((g) => {
              const active = activeGroup === g.name
              return (
                <button
                  key={g.name}
                  type="button"
                  onClick={() => {
                    setActiveGroup(g.name)
                    setRenamingGroup(false)
                    setConfirmDeleteGroup(false)
                  }}
                  className="cursor-pointer rounded-full px-2.5 py-1 text-[11px] font-medium transition-colors"
                  style={{
                    background: active ? 'var(--accent)' : 'var(--surface-muted)',
                    color: active ? 'var(--accent-fg)' : 'var(--text-secondary)',
                    border: active ? 'none' : '1px solid var(--border-subtle)',
                  }}
                >
                  {g.name} ({g.count})
                </button>
              )
            })}
          </div>
        )}

        {/* Active Group Actions */}
        {activeGroup !== 'ALL' && (
          <div
            className="flex flex-wrap items-center justify-between gap-2 rounded-xl px-3 py-2"
            style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
          >
            {renamingGroup ? (
              <div className="flex flex-1 items-center gap-1.5">
                <input
                  type="text"
                  autoFocus
                  maxLength={32}
                  value={groupDraftName}
                  onChange={(e) => setGroupDraftName(e.target.value)}
                  onFocus={(e) => e.currentTarget.select()}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter') {
                      e.preventDefault()
                      commitGroupRename()
                    } else if (e.key === 'Escape') {
                      e.preventDefault()
                      setRenamingGroup(false)
                    }
                  }}
                  className="h-7 min-w-0 flex-1 rounded-lg px-2 text-xs font-semibold outline-none"
                  style={{
                    background: 'var(--stage-bg)',
                    border: '1px solid var(--accent)',
                    color: 'var(--text-primary)',
                  }}
                />
                <button
                  type="button"
                  onClick={commitGroupRename}
                  className="flex h-7 cursor-pointer items-center gap-1 rounded-lg px-2.5 text-xs font-semibold"
                  style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
                >
                  <Check className="h-3.5 w-3.5" />
                  <span>确认</span>
                </button>
                <button
                  type="button"
                  onClick={() => setRenamingGroup(false)}
                  className="h-7 cursor-pointer rounded-lg px-2 text-xs"
                  style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
                >
                  取消
                </button>
              </div>
            ) : (
              <>
                <div className="flex items-center gap-2 text-xs font-semibold">
                  <span>分组：{activeGroup}</span>
                  <span className="font-mono-num text-[11px] font-normal" style={{ color: 'var(--text-muted)' }}>
                    {filtered.length} 款
                  </span>
                </div>
                <div className="flex items-center gap-1.5">
                  <button
                    type="button"
                    onClick={() => {
                      sendCmd('importLibraryGroup', { groupName: activeGroup })
                      onClose()
                    }}
                    className="flex cursor-pointer items-center gap-1 rounded-lg px-2.5 py-1 text-[11px] font-semibold hover:opacity-90"
                    style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
                  >
                    <Download className="h-3 w-3" />
                    <span>整组导入画布</span>
                  </button>
                  <button
                    type="button"
                    onClick={() => {
                      setGroupDraftName(activeGroup)
                      setRenamingGroup(true)
                    }}
                    className="flex cursor-pointer items-center gap-1 rounded-lg px-2 py-1 text-[11px] font-medium hover:opacity-85"
                    style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
                  >
                    <Pencil className="h-3 w-3" />
                    <span>重命名分组</span>
                  </button>
                  {confirmDeleteGroup ? (
                    <button
                      type="button"
                      onClick={() => {
                        sendCmd('deleteLibraryGroup', { groupName: activeGroup })
                        setConfirmDeleteGroup(false)
                      }}
                      className="flex cursor-pointer items-center gap-1 rounded-lg bg-red-500 px-2.5 py-1 text-[11px] font-semibold text-white"
                    >
                      <Trash2 className="h-3 w-3" />
                      <span>确认删除整组</span>
                    </button>
                  ) : (
                    <button
                      type="button"
                      onClick={() => setConfirmDeleteGroup(true)}
                      className="flex cursor-pointer items-center gap-1 rounded-lg px-2 py-1 text-[11px] font-medium text-red-500 hover:bg-red-500/10"
                      style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
                    >
                      <Trash2 className="h-3 w-3" />
                      <span>删除分组</span>
                    </button>
                  )}
                </div>
              </>
            )}
          </div>
        )}

        {/* Library Cards */}
        {entries.length === 0 ? (
          <div
            className="flex flex-col items-center justify-center gap-2 rounded-2xl border border-dashed py-10 text-center"
            style={{ borderColor: 'var(--border-strong)', color: 'var(--text-muted)' }}
          >
            <Library className="h-8 w-8 opacity-55" />
            <div className="text-xs font-semibold" style={{ color: 'var(--text-primary)' }}>
              眼珠库暂无素材
            </div>
            <div className="max-w-md px-4 text-[11px] leading-relaxed">
              点击左侧素材组或单款卡片的「存入眼珠库」，或点上方「当前画布存库」即可保存。
            </div>
          </div>
        ) : filtered.length === 0 ? (
          <div className="py-8 text-center text-xs" style={{ color: 'var(--text-muted)' }}>
            没有匹配的眼珠素材
          </div>
        ) : (
          <div className="grid max-h-[380px] grid-cols-1 gap-2 overflow-y-auto pr-1 sm:grid-cols-2">
            {filtered.map((entry) => {
              const checked = selectedIds.includes(entry.id)
              const isEditing = editingEntryId === entry.id
              return (
                <div
                  key={entry.id}
                  onClick={() => {
                    if (!isEditing) toggleSelect(entry.id)
                  }}
                  className="flex cursor-pointer items-center gap-2.5 rounded-xl p-2.5 transition-colors"
                  style={{
                    background: checked ? 'var(--accent-soft)' : 'var(--surface-muted)',
                    border: checked ? '1px solid var(--accent)' : '1px solid var(--border-subtle)',
                  }}
                >
                  <button
                    type="button"
                    onClick={(e) => {
                      e.stopPropagation()
                      toggleSelect(entry.id)
                    }}
                    className="shrink-0 cursor-pointer"
                    style={{ color: checked ? 'var(--accent)' : 'var(--text-muted)' }}
                  >
                    {checked ? <CheckSquare className="h-4 w-4" /> : <Square className="h-4 w-4" />}
                  </button>

                  <div
                    className="relative h-11 w-11 shrink-0 overflow-hidden rounded-full"
                    style={{ background: 'var(--stage-bg)', border: '1px solid var(--border-subtle)' }}
                  >
                    {entry.thumbUrl && (
                      <img src={entry.thumbUrl} alt={entry.name} className="h-full w-full object-cover" />
                    )}
                    {entry.hasPairedRight && (
                      <span
                        className="absolute right-0 bottom-0 left-0 bg-black/60 text-center text-[8.5px] font-semibold text-white"
                      >
                        成对
                      </span>
                    )}
                  </div>

                  <div className="min-w-0 flex-1">
                    {isEditing ? (
                      <div className="flex items-center gap-1" onClick={(e) => e.stopPropagation()}>
                        <input
                          type="text"
                          autoFocus
                          maxLength={32}
                          value={editingEntryName}
                          onChange={(e) => setEditingEntryName(e.target.value)}
                          onFocus={(e) => e.currentTarget.select()}
                          onKeyDown={(e) => {
                            if (e.key === 'Enter') {
                              e.preventDefault()
                              commitEntryRename()
                            } else if (e.key === 'Escape') {
                              e.preventDefault()
                              setEditingEntryId(null)
                            }
                          }}
                          className="h-6 min-w-0 flex-1 rounded px-1.5 text-xs font-semibold outline-none"
                          style={{
                            background: 'var(--stage-bg)',
                            border: '1px solid var(--accent)',
                            color: 'var(--text-primary)',
                          }}
                        />
                        <button
                          type="button"
                          onClick={commitEntryRename}
                          className="flex h-6 w-6 shrink-0 cursor-pointer items-center justify-center rounded"
                          style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
                        >
                          <Check className="h-3 w-3" />
                        </button>
                      </div>
                    ) : (
                      <div className="flex items-center gap-1">
                        <span
                          className="font-mono-num shrink-0 rounded px-1 py-0.2 text-[9.5px] font-bold"
                          style={{ background: 'var(--stage-bg)', color: 'var(--text-secondary)' }}
                        >
                          {entry.code}
                        </span>
                        <span className="truncate text-xs font-semibold" style={{ color: 'var(--text-primary)' }}>
                          {entry.name}
                        </span>
                      </div>
                    )}
                    <div className="font-mono-num mt-0.5 flex flex-wrap items-center gap-1.5 text-[10px]" style={{ color: 'var(--text-muted)' }}>
                      <span className="truncate">{entry.groupName}</span>
                      <span>·</span>
                      <span>{entry.nominalDiameterMm.toFixed(1)}mm</span>
                      <span>·</span>
                      <span>{Math.round(entry.sourceDpi)} DPI</span>
                      {entry.eyeBaseDiameterMmOverride != null && (
                        <span>· 底{entry.eyeBaseDiameterMmOverride.toFixed(1)}</span>
                      )}
                    </div>
                  </div>

                  <div className="flex shrink-0 flex-col gap-1" onClick={(e) => e.stopPropagation()}>
                    <button
                      type="button"
                      onClick={() => {
                        sendCmd('importLibraryEntries', { entryIds: [entry.id] })
                        onClose()
                      }}
                      className="cursor-pointer rounded-md px-2 py-1 text-[10.5px] font-semibold hover:opacity-90"
                      style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
                    >
                      导入
                    </button>
                    <div className="flex items-center justify-end gap-0.5">
                      <button
                        type="button"
                        title="重命名此条目"
                        onClick={() => {
                          setEditingEntryId(entry.id)
                          setEditingEntryName(entry.name)
                        }}
                        className="flex h-5 w-5 cursor-pointer items-center justify-center rounded hover:bg-black/10"
                        style={{ color: 'var(--text-secondary)' }}
                      >
                        <Pencil className="h-2.5 w-2.5" />
                      </button>
                      <button
                        type="button"
                        title="从眼珠库移除"
                        onClick={() => sendCmd('deleteLibraryEntry', { entryId: entry.id })}
                        className="flex h-5 w-5 cursor-pointer items-center justify-center rounded text-red-500/80 hover:bg-red-500/10 hover:text-red-500"
                      >
                        <Trash2 className="h-2.5 w-2.5" />
                      </button>
                    </div>
                  </div>
                </div>
              )
            })}
          </div>
        )}
      </div>
    </ModalShell>
  )
}
