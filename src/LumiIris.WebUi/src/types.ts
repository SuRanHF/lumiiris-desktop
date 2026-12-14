export type DesktopUiThemeStyle = 'REUI' | 'CLAUDE_CODE' | 'ANTIGRAVITY' | 'CODEX'
export type ThemeColorMode = 'SYSTEM' | 'LIGHT' | 'PRO_DARK'
export type DesktopLayoutDensity = 'COZY' | 'COMPACT'
export type UnitType = 'MM' | 'CM' | 'INCH'
export type ArrangementMode = 'GRID' | 'HONEYCOMB'
export type MarginAlignmentMode = 'DISTRIBUTE_TO_MARGINS' | 'ANCHOR_TOP_LEFT' | 'CENTER_COMPACT'
export type LayoutUnitMode = 'SINGLE' | 'PAIR'
export type FillStrategy = 'AUTO_FILL_SINGLE' | 'MIXED_BATCH'
export type MultiColorOrderMode = 'GROUPED_BLOCKS' | 'INTERLEAVED'
export type GroupSplitDirection = 'TOP_BOTTOM' | 'LEFT_RIGHT'
export type CutLineStyle = 'SOLID' | 'DASHED'
export type OutputColorMode = 'RGB' | 'CMYK'
export type ShowcaseTemplateStyle = 'GRID_CARD' | 'COLOR_CHART' | 'DETAIL_LONG'
export type WatermarkPosition = 'BOTTOM_RIGHT' | 'BOTTOM_CENTER' | 'TILED'

export interface OptionItem<T> {
  value: T
  label: string
  subtitle?: string | null
}

export interface PresetSizeItem {
  diameterMm: number
  baseDiameterMm?: number | null
  label: string
  scaleHint: string
}

export interface StudioCatalog {
  paperPresets: OptionItem<string>[]
  displayUnits: OptionItem<UnitType>[]
  colorModes: OptionItem<OutputColorMode>[]
  arrangementModes: OptionItem<ArrangementMode>[]
  unitModes: OptionItem<LayoutUnitMode>[]
  fillStrategies: OptionItem<FillStrategy>[]
  multiColorOrderModes: OptionItem<MultiColorOrderMode>[]
  cutLineStyles: OptionItem<CutLineStyle>[]
  dpiOptions: OptionItem<number>[]
  showcaseTemplates: OptionItem<ShowcaseTemplateStyle>[]
  watermarkPositions: OptionItem<WatermarkPosition>[]
  themeModes: OptionItem<ThemeColorMode>[]
  uiStyles: OptionItem<DesktopUiThemeStyle>[]
  densities: OptionItem<DesktopLayoutDensity>[]
  eyeSizePresets: PresetSizeItem[]
  highlightOverlays: OptionItem<string>[]
}

export interface PlacedEyeItem {
  instanceId: string
  assetId: string
  label: string
  centerXMm: number
  centerYMm: number
  targetWidthMm: number
  targetHeightMm: number
  printedWidthMm: number
  printedHeightMm: number
  effectiveCenterXMm: number
  effectiveCenterYMm: number
  irisRatio: number
  rotationDeg: number
  mirrorHorizontal: boolean
  isRightEyeInPair: boolean
  manualOffsetXMm: number
  manualOffsetYMm: number
  deleted: boolean
  stemPrintedWidthMm?: number
  stemPrintedHeightMm?: number
  printedBaseDiameterMm?: number
}

export type ZoneLabelPlacement =
  | 'RIGHT_STRIP'
  | 'LEFT_STRIP'
  | 'TOP_STRIP'
  | 'BOTTOM_STRIP'
  | 'CORNER_TOP_LEFT'
  | 'CORNER_BOTTOM_RIGHT'

export interface ZoneLabelOffsetMm {
  deltaXMm: number
  deltaYMm: number
}

export interface ZoneLabelConfig {
  enabled: boolean
  placement: ZoneLabelPlacement
  reserveBandMm: number
  fontSizePt: number
  colorArgb: number
  bold: boolean
  prefix: string
  suffix: string
  showDividerLine: boolean
  customTextByZoneKey?: Record<string, string> | null
  manualOffsetsByZoneKey?: Record<string, ZoneLabelOffsetMm> | null
}

export interface PageZoneLabelItem {
  zoneKey: string
  text: string
  centerXMm: number
  centerYMm: number
  boxLeftMm: number
  boxTopMm: number
  boxWidthMm: number
  boxHeightMm: number
  manualOffsetXMm: number
  manualOffsetYMm: number
  effectiveCenterXMm?: number
  effectiveCenterYMm?: number
}

export interface LayoutPage {
  pageIndex: number
  widthMm: number
  heightMm: number
  items: PlacedEyeItem[]
  zoneLabels?: PageZoneLabelItem[] | null
}

export interface MarginsMm {
  top: number
  bottom: number
  left: number
  right: number
}

export interface PrintGuidesConfig {
  cutCircleEnabled: boolean
  cutCircleStyle: CutLineStyle
  cutCircleColorArgb: number
  cutCircleStrokeMm: number
  crosshairEnabled: boolean
  bleedMm: number
  irisGuideEnabled: boolean
  irisGuideColorArgb: number
  labelEnabled: boolean
  labelFontSizePt: number
  colorCalibrationBarEnabled: boolean
  applyShowcaseWatermark: boolean
}

export interface OpticalCompensationConfig {
  enabled: boolean
  magnificationFactor: number
}

export interface EyeBaseConfig {
  enabled: boolean
  defaultDiameterMm: number
  colorArgb: number
  softRimShadowEnabled: boolean
  softRimShadowStrength: number
  softRimShadowColorArgb: number
  stemGuideEnabled: boolean
  stemGuideStyle: CutLineStyle
  stemGuideColorArgb: number
}

export interface ShowcaseConfig {
  templateStyle: ShowcaseTemplateStyle
  columns: number
  cardPaddingMm: number
  itemSpacingMm: number
  cornerRadiusMm: number
  shadowEnabled: boolean
  showItemCode: boolean
  showSizeBadge: boolean
  headerTitle: string
  subtitle: string
  watermarkText: string
  watermarkEnabled: boolean
  watermarkOpacity: number
  watermarkPosition: WatermarkPosition
  watermarkDensity: number
  watermarkScale: number
  watermarkAngleDeg: number
  watermarkCustomImagePath?: string | null
  backgroundColorArgb: number
  cardColorArgb: number
  exportWidthPx: number
}

export interface LayoutConfig {
  paperPresetId: string
  paperWidthMm: number
  paperHeightMm: number
  landscapePaper: boolean
  dpi: number
  colorMode: OutputColorMode
  displayUnit: UnitType
  margins?: MarginsMm | null
  backgroundColorArgb: number
  arrangementMode: ArrangementMode
  unitMode: LayoutUnitMode
  fillStrategy: FillStrategy
  multiColorOrderMode: MultiColorOrderMode
  horizontalGapMm: number
  verticalGapMm: number
  pairInnerGapMm: number
  pairRightEyeMirror: boolean
  autoMultiPage: boolean
  marginAlignment?: MarginAlignmentMode
  safeSpacingGuardEnabled?: boolean
  guides?: PrintGuidesConfig | null
  opticalCompensation?: OpticalCompensationConfig | null
  showcaseConfig?: ShowcaseConfig | null
  eyeBase?: EyeBaseConfig | null
  groupSplitDirection?: GroupSplitDirection
  zoneLabel?: ZoneLabelConfig | null
}

export interface AssetItemDto {
  id: string
  name: string
  code: string
  nominalDiameterMm: number
  printedSizeMm: number
  targetWidthMm: number
  targetHeightMm: number
  irisRatio: number
  rotationDeg: number
  mirrorHorizontal: boolean
  desiredCount: number
  hasPairedRight: boolean
  sizeSummary: string
  sourceBadge: string
  isSelected: boolean
  thumbUrl?: string | null
  leftRenderUrl: string
  rightRenderUrl?: string | null
  originalPhysicalHeightMm?: number
  sourceDpi?: number
  importGroupId?: string
  importGroupName?: string
  enabled?: boolean
  eyeBaseEnabledOverride?: boolean | null
  eyeBaseDiameterMmOverride?: number | null
  effectiveEyeBaseActive?: boolean
  effectiveEyeBaseDiameterMm?: number
  layoutWeightDelta?: number
  effectiveLayoutWeight?: number
  placedUnitCount?: number
  colorFamilyId?: string | null
  colorFamilyName?: string | null
  colorFamilyHex?: string | null
  colorFamilyMemberCount?: number
}

export interface AssetGroupDto {
  id: string
  name: string
  assetCount: number
  minDiameterMm: number
  maxDiameterMm: number
  displayDiameterMm: number
  diameterSummary: string
  minDesiredCount: number
  maxDesiredCount: number
  displayDesiredCount: number
  countSummary: string
  assets: AssetItemDto[]
  enabled?: boolean
  enabledCount?: number
  hasEyeBaseOverride?: boolean
  effectiveEyeBaseActive?: boolean
  displayEyeBaseDiameterMm?: number
  eyeBaseSummary?: string
}

export interface PresetItemDto {
  id: string
  name: string
  description: string
  exportTag?: string | null
  exportNameTemplate?: string | null
  exportDirectoryOverride?: string | null
}

export interface EyeLibraryEntryDto {
  id: string
  name: string
  code: string
  groupName: string
  nominalDiameterMm: number
  hasPairedRight: boolean
  sourceDpi: number
  originalPhysicalHeightMm: number
  thumbUrl?: string | null
  rightThumbUrl?: string | null
  createdAtEpochMs: number
  updatedAtEpochMs: number
  eyeBaseDiameterMmOverride?: number | null
}

export interface WorkspaceStateDto {
  currentProjectId: string
  projectName: string
  config: LayoutConfig
  currentPage?: LayoutPage | null
  currentPageIndex: number
  pageCount: number
  hasAssets: boolean
  hasMultiplePages: boolean
  canUndo: boolean
  canRedo: boolean
  selectedAssetId?: string | null
  selectedPlacedInstanceId?: string | null
  showSnapGrid: boolean
  zoomPercent: number
  isBusy: boolean
  statusMessage: string
  lastPresetName?: string | null
  inspectorTabIndex: number
  batchAllAssetsCount: number
  allAssetsCountSummary: string
  currentPageLabel: string
  currentPlanSummary: string
  opticalPreviewText: string
  isPaperTransparent: boolean
  isPaperWhite: boolean
  isPaperCustomColor: boolean
  paperBackgroundHex: string
  paperBackgroundStatusText: string
  paperBackgroundBadgeHint: string
  exportPrintPngButtonText: string
  exportPrintPngTooltip: string
  isCustomPaper: boolean
  isMixedBatchMode: boolean
  assets: AssetItemDto[]
  savedPresets: PresetItemDto[]
  importOriginalSize?: boolean
  exportPrintPsdButtonText?: string
  exportPrintPsdTooltip?: string
  assetGroups?: AssetGroupDto[]
  libraryEntries?: EyeLibraryEntryDto[]
  hasCustomWeights?: boolean
  hasColorFamilies?: boolean
  exportDirectoryPath?: string
  isCustomExportDirectory?: boolean
  exportNameTemplate?: string
  exportBaseNameOverride?: string
  exportTag?: string
  exportFileNamePreview?: string
  exportToastSeq?: number
  exportToastMessage?: string
  exportToastFilePath?: string | null
  quickBatch?: QuickBatchStateDto | null
}

export type QuickBatchExportFormat = 'PSD' | 'PNG' | 'PDF'
export type QuickBatchSplitOverride = 'FOLLOW_CURRENT' | 'TOP_BOTTOM' | 'LEFT_RIGHT'

export interface QuickBatchJobDto {
  id: string
  sizesMm: number[]
  splitDirectionOverride: QuickBatchSplitOverride
  enabled: boolean
  customTagOverride?: string | null
  sizeWeightDeltas?: number[] | null
  assetWeightDeltaOverrides?: Record<string, number> | null
}

export interface QuickBatchPresetDto {
  id: string
  name: string
  format: QuickBatchExportFormat
  jobs: QuickBatchJobDto[]
}

export interface QuickBatchStateDto {
  format: QuickBatchExportFormat
  jobs: QuickBatchJobDto[]
  presets: QuickBatchPresetDto[]
  isExporting: boolean
  progressCurrent: number
  progressTotal: number
  progressLabel: string
  lastExportedPaths: string[]
}

export interface ShowcaseStateDto {
  config: ShowcaseConfig
  planSummary: string
  widthPx: number
  heightPx: number
  columns: number
  cardCount: number
  backgroundColorHex: string
  cardColorHex: string
  previewUrl: string
}

export interface AppVersionInfo {
  versionCode: number
  versionName: string
  changelog: string
  accessCode: string
  sha256: string
  fileSizeBytes: number
  publishedAt: string
}

export interface InAppNotice {
  id: string
  title: string
  body: string
  priority: string
  actionLabel?: string | null
  actionUrl?: string | null
}

export interface RemoteResourcePack {
  id: string
  name: string
  type: string
  description: string
  version: number
}

export interface ProjectSummaryDto {
  id: string
  name: string
  subtitle: string
  assetCount: number
}

export interface SettingsStateDto {
  currentVersionCode: number
  currentVersionName: string
  currentPlatformLabel: string
  isolatedUpdateRepoHint: string
  exportDirectoryPath: string
  shortcutStatusText: string
  canInstallToLocalPrograms: boolean
  isWindowsPlatform: boolean
  autoCheckUpdateOnLaunch: boolean
  developerModeEnabled: boolean
  serverBaseUrl: string
  fallbackDownloadUrl: string
  serverStatusText: string
  isCheckingUpdate: boolean
  isDownloadingUpdate: boolean
  downloadProgressPercent: number
  updateStatusText: string
  availableUpdate?: AppVersionInfo | null
  forceUpdateRequired: boolean
  showFallbackLinkPrompt: boolean
  savedProjects: ProjectSummaryDto[]
  notices: InAppNotice[]
  remotePacks: RemoteResourcePack[]
  isCustomExportDirectory?: boolean
  directSaveExportWithoutPrompt?: boolean
  autoOpenFolderAfterExport?: boolean
}

export interface PsdColorVariantCandidateDto {
  layerId: string
  name: string
  swatchHex: string
  isSelected: boolean
  thumbUrl?: string | null
}

export interface PsdLayerNodeDto {
  id: string
  name: string
  isGroup: boolean
  depth: number
  indentPx: number
  kindBadge: string
  visible: boolean
  isSelectedForSplit: boolean
  opacity: number
}

export interface PsdImportSessionDto {
  sourceFileName: string
  headerSummary: string
  selectedModeIndex: number
  includeBackground: boolean
  orderMode: MultiColorOrderMode
  isGridVariantView: boolean
  hasColorVariants: boolean
  hasTopLevelSplitItems: boolean
  colorModeTabTitle: string
  splitModeTabTitle: string
  variantSelectionStatus: string
  selectedVariantCount: number
  selectedSplitCount: number
  compositePreviewUrl?: string | null
  variantCandidates: PsdColorVariantCandidateDto[]
  layerNodes: PsdLayerNodeDto[]
  topLevelSplitItems: PsdLayerNodeDto[]
  useOriginalSize?: boolean
  dpiSummary?: string
}

export interface SplitCandidateDto {
  index: number
  title: string
  subtitle: string
  isRecommended: boolean
  isPairRepresentative: boolean
  isSelected: boolean
  thumbUrl?: string | null
}

export interface SplitPairCandidateDto {
  pairIndex: number
  leftIndex: number
  rightIndex: number
  title: string
  subtitle: string
  isRecommended: boolean
  isSelected: boolean
  leftThumbUrl?: string | null
  rightThumbUrl?: string | null
  colorFamilyIndex?: number
  colorFamilyLabel?: string | null
  swatchHex?: string | null
}

export interface MultiEyeSplitDto {
  sourceFileName: string
  summaryTitle: string
  stepSubtitle: string
  previewImageUrl?: string | null
  isSingleModeExpanded: boolean
  autoStripWhiteBackground: boolean
  canImportUnsplit: boolean
  hasPairGroups: boolean
  isColorVariantBatch: boolean
  colorVariantCount: number
  selectedCount: number
  selectedPairCount: number
  canConfirmPairs: boolean
  canConfirmSingles: boolean
  canManualPairFromSingles: boolean
  manualPairCount: number
  primaryPairConfirmText: string
  primarySingleConfirmText: string
  manualPairConfirmText: string
  candidates: SplitCandidateDto[]
  pairCandidates: SplitPairCandidateDto[]
  useOriginalSize?: boolean
  dpiSummary?: string
}

export interface QuickImportDraftDto {
  headerText: string
  assetName: string
  previewImageUrl?: string | null
  diameterMm: number
  irisRatio: number
  fillStrategy: FillStrategy
  desiredCount: number
  horizontalGapMm: number
  verticalGapMm: number
  unitMode: LayoutUnitMode
  verticalContentRatio: number
  targetWidthMm: number
  targetHeightMm: number
  useOriginalSize?: boolean
  nativeSizeSummary?: string
}

export interface BatchResizeDto {
  initialDiameterMm: number
  assetCount: number
}

export interface AssetEditDto {
  assetId: string
  name: string
  code: string
  circularCrop: boolean
  removeBgEnabled: boolean
  bgThreshold: number
  bgFeather: number
  hueShiftDeg: number
  saturation: number
  brightness: number
  contrast: number
  overlayId: string
  overlayOpacity: number
}

export interface ExportCompleteDto {
  title: string
  filePath: string
  mimeType: string
  suggestedBaseName?: string
  extension?: string
  targetExportDirectory?: string
}

export interface ModalsStateDto {
  psdImport?: PsdImportSessionDto | null
  multiEyeSplit?: MultiEyeSplitDto | null
  quickImport?: QuickImportDraftDto | null
  batchResize?: BatchResizeDto | null
  assetEdit?: AssetEditDto | null
  exportComplete?: ExportCompleteDto | null
}

export interface CustomThemePalette {
  id: string
  name: string
  accentHex: string
  stageLightHex?: string | null
  stageDarkHex?: string | null
  sidebarLightHex?: string | null
  sidebarDarkHex?: string | null
}

export interface AppStateDto {
  navIndex: number
  uiStyle: DesktopUiThemeStyle
  colorMode: ThemeColorMode
  effectiveDark: boolean
  layoutDensity: DesktopLayoutDensity
  isMaximized: boolean
  cloudDriveTip: string
  activeBannerNotice?: InAppNotice | null
  catalog: StudioCatalog
  workspace: WorkspaceStateDto
  showcase: ShowcaseStateDto
  settings: SettingsStateDto
  modals: ModalsStateDto
  customPaletteEnabled: boolean
  activeCustomPalette?: CustomThemePalette | null
  savedCustomPalettes: CustomThemePalette[]
}
