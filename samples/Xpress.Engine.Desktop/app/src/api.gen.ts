// GENERADO por scripts/api-types.mjs desde el openapi.json del servidor: no se edita a mano.
// Para cambiarlo se cambia el servidor (Xpress.Engine.Server), se pasa ContractTests y se ejecuta
// «npm run api:types».

export interface AcceleratedCodec {
  acceleration: Acceleration;
  codec: VideoCodec;
}

export type Acceleration = 'off' | 'auto' | 'nvidia' | 'intel' | 'amd' | 'apple';

export interface AddFavoriteRequest {
  paths?: string[] | null;
  device?: string | null;
  folder?: string | null;
  name?: string | null;
}

export interface AddHelperRequest {
  folder: string;
}

export interface AddHelperResponse {
  volume: string;
  folder: string;
  files: number;
  bytes: number;
}

export interface AddJobsFile {
  source: string;
  output: string;
  audioTracks?: string[] | null;
  subtitleTracks?: string[] | null;
}

export interface AddJobsItem {
  source: string;
  id: string | null;
  problem: Problem | null;
}

export interface AddJobsRequest {
  files: AddJobsFile[];
  profile: ConvertProfile;
  overwrite?: boolean;
  profileName?: string | null;
}

export interface AddPathsRequest {
  paths: string[];
}

export interface AddPlaceRequest {
  path: string;
}

export interface AddShareRequest {
  path: string;
}

export interface AddTargetRequest {
  path: string;
}

export interface AddTargetResponse {
  id: number;
}

export type Ahead = 'off' | 'root' | 'two' | 'full';

export interface AnalyzeFileRequest {
  source: string;
  profile: ConvertProfile;
  audioTracks?: string[] | null;
  subtitleTracks?: string[] | null;
}

export interface AnalyzeFileResponse {
  media: MediaFile | null;
  estimate: SizeEstimate | null;
  audioTracks: string[];
  subtitleTracks: string[];
  problem: Problem | null;
}

export type AudioCodec = 'auto' | 'aac' | 'mp3' | 'mp2' | 'ac3' | 'copy';

export interface AudioProfile {
  codec?: AudioCodec;
  kbps?: number;
  channels?: number | null;
  sampleRate?: number | null;
  volumeDb?: number;
  normalize?: boolean;
  keepAll?: boolean;
  languages?: string[] | null;
}

export interface AudioTrack {
  id: string;
  stream: number;
  codec: string;
  language: string | null;
  title: string | null;
  channels: number;
  sampleRate: number;
  kbps: number | null;
  isDefault: boolean;
}

export type BlockMemory = 'managed' | 'native';

export interface CalculateChecksumsRequest {
  paths: string[];
  kind?: ChecksumKind;
}

export interface CancelFileResponse {
  cancelled: boolean;
}

export interface CancelJobsRequest {
  ids: string[];
}

export interface CancelReaderResponse {
  cancelled: number;
}

export interface CheckChecksumsRequest {
  list: string;
}

export type ChecksumKind = 'sha256' | 'md5' | 'sha1' | 'sha512';

export interface ClearNoRoomResponse {
  removed: number;
}

export interface CloneTargetRequest {
  from: number;
  targets: number[];
}

export interface CloneTargetResponse {
  id: number;
}

export interface CompareFoldersRequest {
  left: string;
  right: string;
  deep?: boolean;
  contents?: boolean;
  ignoreDates?: boolean;
  toleranceMs?: number;
  hidden?: boolean;
}

export type ConvertProblem = 'toolsMissing' | 'sourceMissing' | 'notMedia' | 'noVideo' | 'noAudio' | 'noSubtitles' | 'trackMissing' | 'subtitleNotInFormat' | 'codecNotInFormat' | 'watermarkMissing' | 'outputExists' | 'outputIsSource' | 'outputTaken' | 'outputNotWritable' | 'noRoom' | 'stalled' | 'toolFailed' | 'incomplete' | 'tracksLost' | 'unexpected';

export interface ConvertProfile {
  format?: OutputFormat;
  video?: VideoProfile | null;
  audio?: AudioProfile | null;
  subtitles?: SubtitleProfile | null;
  watermark?: Watermark | null;
}

export interface ConvertSettings {
  parallel?: number;
  isPaused?: boolean;
}

export interface CopyFavoriteRequest {
  targets?: number[] | null;
  paths?: string[] | null;
}

export interface CopyFirstRequest {
  ids: number[];
}

export interface CopyFirstResponse {
  moved: number;
}

export type CopyMode = 'copy' | 'differences' | 'mirror' | 'sync';

export interface CopyRequest {
  paths: string[];
  targets: number[];
  mode?: CopyMode;
  structure?: StructureMode | null;
  customFolder?: string | null;
  into?: string | null;
  onlyFiles?: boolean;
  move?: SourceRemoval | null;
}

export interface CopySettings {
  general?: GeneralSettings;
  files?: FileSettings;
  structure?: StructureSettings;
  unbuffered?: UnbufferedSettings;
  devices?: DeviceSettings;
  memory?: MemorySettings;
  explorer?: ExplorerSettings;
}

export interface CopyStarted {
  id: number;
}

export interface CreateFolderRequest {
  parent: string;
  name: string;
}

export interface CreateFolderResponse {
  path: string;
}

export interface DaySummary {
  day: string;
  files: number;
  bytes: number;
  recopied: number;
  failed: number;
  deleted: number;
  deletedBytes: number;
  devices: DaySummaryDevice[];
}

export interface DaySummaryDevice {
  session: string;
  name: string;
  kind: DeviceKind | null;
  root: string;
  start: string;
  end: string;
  files: number;
  bytes: number;
  recopied: number;
  failed: number;
  deleted: number;
  deletedBytes: number;
  speed: number;
  items: DaySummaryItem[];
}

export interface DaySummaryItem {
  path: string;
  size: number;
  at: string;
  what: HistoryEvent;
  isRecopy: boolean;
  reason: string | null;
}

export interface DeletePathsRequest {
  paths: string[];
  toTrash?: boolean;
}

export interface DeliverChangesRequest {
  folders: string[];
  stamp: string;
}

export type DeviceBus = 'unknown' | 'usb' | 'sata' | 'nvme' | 'sas' | 'raid' | 'scsi' | 'ata' | 'sdCard' | 'thunderbolt' | 'fireWire' | 'appleFabric' | 'spaces' | 'virtual' | 'network';

export type DeviceKind = 'boot' | 'internal' | 'external' | 'memory' | 'phone' | 'network';

export interface DeviceSettings {
  autoMount?: boolean;
  phonePause?: PauseAt;
}

export interface DeviceView {
  id: string;
  name: string;
  label: string | null;
  alias: string | null;
  root: string;
  totalBytes: number;
  freeBytes: number;
  format: string;
  isSystem: boolean;
  target: number | null;
  kind: DeviceKind;
  detectedKind: DeviceKind;
  bus: DeviceBus;
  model: string | null;
  visible: boolean;
  canDelete: boolean;
  canMove: boolean;
  readsAhead: boolean | null;
  ahead: DeviceViewAheadNow | null;
  problem: string | null;
}

export interface DeviceViewAheadNow {
  depth: Ahead;
  folders: number;
  pending: number;
}

export type DifferenceKind = 'same' | 'onlyLeft' | 'onlyRight' | 'leftNewer' | 'rightNewer' | 'different' | 'clash' | 'unread';

export interface DiskViewSettings {
  ahead?: Ahead;
  fromMemory?: boolean;
  skip?: string[];
  hideSkipped?: boolean;
}

export type Effort = 'fast' | 'balanced' | 'best';

export type EntryEdit = 'none' | 'creating' | 'renaming' | 'deleting' | null;

export type EntryKind = 'other' | 'folder' | 'video' | 'audio' | 'image';

export type EntryState = 'none' | 'delivered' | 'copying' | 'queued' | 'failed' | 'partial' | null;

export interface EntryView {
  name: string;
  path: string;
  isFolder: boolean;
  length: number | null;
  modified: string | null;
  isHidden: boolean | null;
  state: EntryState | null;
  progress: number | null;
  pending: number | null;
  failed: number | null;
  items: number | null;
  isSkipped: boolean | null;
  edit: EntryEdit | null;
  newName: string | null;
}

export interface Error {
  code: string;
  message: string;
  fields?: Record<string, string> | null;
}

export type Existing = 'keepBoth' | 'skip' | 'replace';

export interface ExplorerSettings {
  disks?: DiskViewSettings;
  memories?: MemoryViewSettings;
  phones?: PhoneViewSettings;
  watchOutside?: boolean;
  recordOutsideDeletes?: boolean;
  recordOutsideCopies?: boolean;
}

export interface Failure {
  path: string;
  reason: string;
}

export interface FavoriteView {
  id: string;
  name: string;
  paths: string[];
  device: string | null;
  folder: string | null;
  isAvailable: boolean;
  missing: string[];
  target: number | null;
  lastUsed: string | null;
}

export interface FileSettings {
  copyEmptyFiles?: boolean;
  sharedChunk?: number;
  smallFiles?: SmallFileCopy;
  smallFileLimit?: number;
  autoRequeueNoRoom?: boolean;
  skipIdentical?: boolean;
  conflicts?: PathConflicts;
  repeats?: RepeatedFiles;
}

export interface FindDuplicatesRequest {
  folders: string[];
  minLength?: number;
  hidden?: boolean;
}

export interface FindFilesRequest {
  paths: string[];
}

export interface ForgetWorkRequest {
  paths: string[];
}

export interface ForgetWorkResponse {
  forgotten: number;
}

export interface FormatInfo {
  format: OutputFormat;
  video: VideoCodec[];
  audio: AudioCodec[];
  keepsSubtitles: boolean;
}

export interface Found {
  total: number;
  entries: FoundEntry[];
}

export interface FoundCopy {
  place: string;
  path: string;
  isConnected: boolean;
}

export interface FoundEntry {
  name: string;
  kind: EntryKind;
  length: number;
  modified: string;
  copies: FoundCopy[];
}

export interface FoundFile {
  path: string;
  relative: string;
  length: number;
}

export interface FoundFiles {
  files: FoundFile[];
  isCut: boolean;
}

export interface FoundView {
  entries: EntryView[];
  isTruncated: boolean;
  unread: number;
}

export type FrameFit = 'inside' | 'bars' | 'stretch';

export interface GeneralSettings {
  language?: TextLanguage;
  moveRemoval?: SourceRemoval;
  sessionHours?: number;
  pauseMinutes?: number | null;
  keepAwake?: boolean;
}

export interface GetCheckedFilesResponse {
  path: string;
  isRight: boolean;
  problem: string | null;
}

export interface GetChecksumsResponse {
  sums: GetChecksumsSum[];
  text: string | null;
}

export interface GetChecksumsSum {
  path: string;
  value: string | null;
  problem: string | null;
}

export interface GetComparisonItem {
  path: string;
  kind: DifferenceKind;
  left: EntryView | null;
  right: EntryView | null;
}

export interface GetComparisonResponse {
  left: string;
  right: string;
  all: GetComparisonItem[];
}

export interface GetCopyEnding {
  completed: number;
  skipped: number;
  failed: number;
  cancelled: number;
  noRoom: number;
}

export interface GetCopyResponse {
  id: number;
  files: number;
  bytes: number;
  filesDone: number;
  bytesDone: number;
  percent: number;
  isPlanned: boolean;
  result: GetCopyEnding | null;
}

export interface GetDuplicatesGroup {
  length: number;
  spare: number;
  files: EntryView[];
}

export interface GetDuplicatesResponse {
  groups: GetDuplicatesGroup[];
  unread: Failure[];
}

export interface GetHealthResponse {
  faults: number;
  last: string | null;
  lastAt: string | null;
  processMemory: number;
}

export type HistoryEvent = 'copied' | 'failed' | 'deleted' | 'moved';

export type JobState = 'waiting' | 'converting' | 'checking' | 'paused' | 'done' | 'failed' | 'cancelled';

export interface LearnFolderRequest {
  folder: string;
  levels?: number | null;
}

export interface ListFolderResponse {
  folder: string;
  parent: string | null;
  entries: EntryView[];
  freeBytes: number | null;
  totalBytes: number | null;
  skippedCount: number;
  fromMemory: boolean;
}

export interface ListJobsItem {
  id: string;
  source: string;
  output: string;
  format: OutputFormat;
  profile: ConvertProfile;
  profileName: string | null;
  state: JobState;
  progress: number;
  speed: number | null;
  secondsLeft: number | null;
  length: number | null;
  seconds: number | null;
  estimate: SizeEstimate | null;
  outputLength: number | null;
  acceleration: Acceleration | null;
  problem: Problem | null;
  addedAt: string;
  startedAt: string | null;
  endedAt: string | null;
  took: number | null;
}

export interface ListMemoryPresetsLevel {
  preset: MemoryPreset;
  mode: MemoryMode;
  sharedRam: number;
  processRam: number;
  extraRam: number;
  keepFreeRam: number;
  limitRam: boolean;
}

export interface ListMemoryPresetsResponse {
  machineRam: number;
  recommended: MemoryPreset;
  presets: ListMemoryPresetsLevel[];
}

export interface ListNoRoomItem {
  id: number;
  path: string;
  source: string;
  length: number;
}

export interface ListRecentResponse {
  drop: RecentDrop;
  targets: number[];
  isAvailable: boolean;
}

export interface ListSessionsNamed {
  name: string;
  session: SessionView;
}

export interface ListSessionsResponse {
  unfinished: SessionView | null;
  saved: ListSessionsNamed[];
}

export interface ListWorkItem {
  id: number;
  path: string;
  length: number;
  state: WorkState;
  first: boolean;
  code: ReasonCode | null;
  reason: string | null;
  source: string | null;
}

export interface MeasurePathsRequest {
  paths: string[];
}

export interface MeasurePathsResponse {
  files: number;
  folders: number;
  bytes: number;
  unread: number;
}

export interface MediaFile {
  path: string;
  length: number;
  seconds: number | null;
  video: VideoTrack | null;
  audio: AudioTrack[];
  subtitles: SubtitleTrack[];
}

export type MemoryMode = 'throughput' | 'bounded';

export type MemoryPreset = 'basic' | 'balanced' | 'advanced';

export interface MemorySettings {
  preset?: MemoryPreset;
  mode?: MemoryMode;
  blocks?: BlockMemory;
  sharedRam?: number | null;
  processRam?: number;
  extraRam?: number;
  keepFreeRam?: number;
  limitRam?: boolean;
}

export interface MemoryViewSettings {
  ahead?: Ahead;
  fromMemory?: boolean;
  skip?: string[];
  hideSkipped?: boolean;
}

export interface MoveJobsRequest {
  ids: string[];
  before?: string | null;
}

export interface MoveWorkRequest {
  ids: number[];
  before?: number | null;
}

export interface MoveWorkResponse {
  moved: boolean;
}

export type NameCase = 'keep' | 'lower' | 'upper' | 'title' | 'sentence';

export interface OpenPathRequest {
  path: string;
  reveal?: boolean;
}

export interface OperationStarted {
  operation: number;
}

export type OperationState = 'waiting' | 'running' | 'done';

export interface OperationView {
  id: number;
  kind: WorkKind;
  state: OperationState;
  paths: string[];
  files: number;
  total: number;
  bytes: number;
  totalBytes: number;
  result: OperationViewOutcome | null;
}

export interface OperationViewOutcome {
  files: number;
  bytes: number;
  failed: Failure[];
  isCancelled: boolean;
}

export type OutputFormat = 'mp4' | 'mkv' | 'avi' | 'mpg' | 'ts' | 'mp3' | 'srt';

export interface PastePathsRequest {
  paths: string[];
  folders: string[];
  move?: boolean;
  existing?: Existing;
}

export type PathConflicts = 'replace' | 'keepFirst';

export type PauseAt = 'now' | 'nextFile';

export interface PauseJobsRequest {
  ids: string[];
}

export interface PhoneViewSettings {
  ahead?: Ahead;
  fromMemory?: boolean;
  skip?: string[];
  hideSkipped?: boolean;
}

export interface PlaceInfo {
  id: string;
  path: string;
  volume: string | null;
  state: PlaceState;
  files: number;
  folders: number;
  bytes: number;
  readAt: string | null;
  needs?: PlaceNeed;
  stamp?: string | null;
}

export type PlaceNeed = 'nothing' | 'table' | 'changes';

export type PlaceState = 'reading' | 'ready' | 'updating' | 'away';

export interface PreviewCopyPlan {
  target: number;
  folders: string[];
  delete: SyncFile[];
  move: SyncMove[];
  copy: SyncFile[];
  refused: ReasonCode | null;
  reason: string | null;
}

export interface PreviewFileRequest {
  source: string;
  profile: ConvertProfile;
  second?: number | null;
  sample?: string | null;
}

export interface PreviewFileResponse {
  image: string;
}

export interface PreviewPasteRequest {
  paths: string[];
  folder: string;
}

export interface PreviewPasteResponse {
  source: EntryView;
  there: EntryView;
}

export interface PreviewRemovalPlan {
  target: number;
  files: number;
  bytes: number;
  different: string[];
  missing: number;
  inWork: number;
  unread: Failure[];
  refused: string | null;
}

export interface PreviewRenamesRequest {
  paths: string[];
  template?: string;
  find?: string | null;
  replace?: string;
  isRegex?: boolean;
  matchCase?: boolean;
  case?: NameCase;
  extension?: string | null;
  start?: number;
  step?: number;
}

export interface PreviewSyncRequest {
  way: SyncWay;
  deleteExtra?: boolean;
}

export interface Problem {
  code: ConvertProblem;
  message: string;
  detail: string | null;
}

export interface ReadDeviceNoteResponse {
  session: string | null;
  at: string | null;
  note: string | null;
}

export type ReaderState = 'reading' | 'waitingWriters' | 'waitingTargets' | 'finished' | 'paused' | 'away';

export type ReasonCode = 'other' | 'emptyFile' | 'sameFile' | 'alreadyQueued' | 'alreadyThere' | 'sourceMissing' | 'sourceChanged' | 'incompleteWrite' | 'diskFull' | 'fileTooLarge' | 'invalidName' | 'pathTooLong' | 'noRoom' | 'sourceUnavailable' | 'stalled' | 'targetDisconnected' | 'alreadyOnTarget' | 'pathTaken' | 'replaced' | 'rootScope' | 'sourceIncomplete' | 'deleteFailed' | 'moveFailed' | 'targetUnreadable' | 'movedInPlace' | 'sourceMoved' | 'moveIncomplete' | 'moveCancelled' | 'sourceChangedBeforeRemoval' | 'removeFailed' | 'sourceSwitched' | 'helperMismatch' | 'targetHung' | 'deviceBusy' | 'markerUnreadable' | 'unbufferedNotSupported' | 'engineClosed' | 'deletedOutside' | 'copiedOutside' | null;

export interface RecentDrop {
  id: string;
  at: string;
  paths: string[];
  targets: RecentTarget[];
  mode: CopyMode;
  onlyFiles: boolean;
  moved: boolean;
  structure?: StructureMode | null;
  customFolder?: string | null;
  into?: string | null;
}

export interface RecentTarget {
  name: string;
  device?: string | null;
}

export interface ReconnectTargetRequest {
  path: string;
}

export interface RefreshTargetResponse {
  files: number;
  bytes: number;
}

export interface RemoveHelperResponse {
  removed: boolean;
}

export interface RemoveJobsRequest {
  ids: string[];
}

export interface RemoveWorkRequest {
  ids: number[];
}

export interface RemoveWorkResponse {
  removed: number;
}

export interface RenamePathRequest {
  path: string;
  name: string;
}

export interface RenamePathResponse {
  path: string;
}

export interface RenamePathsRequest {
  steps: RenameStepView[];
}

export interface RenameStepView {
  path: string;
  newName: string;
  problem?: string | null;
}

export type RepeatedFiles = 'skipAcrossDrops' | 'copyEveryPath' | 'skipAlways';

export interface RequeueNoRoomRequest {
  ids?: number[] | null;
}

export interface RequeueNoRoomResponse {
  copy: number | null;
}

export interface Result {
  ok: boolean;
  error?: Error | null;
}

export interface ResultOfAddHelperResponse {
  ok: boolean;
  data?: AddHelperResponse | null;
  error?: Error | null;
}

export interface ResultOfAddTargetResponse {
  ok: boolean;
  data?: AddTargetResponse | null;
  error?: Error | null;
}

export interface ResultOfAnalyzeFileResponse {
  ok: boolean;
  data?: AnalyzeFileResponse | null;
  error?: Error | null;
}

export interface ResultOfCancelFileResponse {
  ok: boolean;
  data?: CancelFileResponse | null;
  error?: Error | null;
}

export interface ResultOfCancelReaderResponse {
  ok: boolean;
  data?: CancelReaderResponse | null;
  error?: Error | null;
}

export interface ResultOfClearNoRoomResponse {
  ok: boolean;
  data?: ClearNoRoomResponse | null;
  error?: Error | null;
}

export interface ResultOfCloneTargetResponse {
  ok: boolean;
  data?: CloneTargetResponse | null;
  error?: Error | null;
}

export interface ResultOfConvertSettings {
  ok: boolean;
  data?: ConvertSettings | null;
  error?: Error | null;
}

export interface ResultOfCopyFirstResponse {
  ok: boolean;
  data?: CopyFirstResponse | null;
  error?: Error | null;
}

export interface ResultOfCopyStarted {
  ok: boolean;
  data?: CopyStarted | null;
  error?: Error | null;
}

export interface ResultOfCreateFolderResponse {
  ok: boolean;
  data?: CreateFolderResponse | null;
  error?: Error | null;
}

export interface ResultOfDaySummary {
  ok: boolean;
  data?: DaySummary | null;
  error?: Error | null;
}

export interface ResultOfFavoriteView {
  ok: boolean;
  data?: FavoriteView | null;
  error?: Error | null;
}

export interface ResultOfForgetWorkResponse {
  ok: boolean;
  data?: ForgetWorkResponse | null;
  error?: Error | null;
}

export interface ResultOfFound {
  ok: boolean;
  data?: Found | null;
  error?: Error | null;
}

export interface ResultOfFoundFiles {
  ok: boolean;
  data?: FoundFiles | null;
  error?: Error | null;
}

export interface ResultOfFoundView {
  ok: boolean;
  data?: FoundView | null;
  error?: Error | null;
}

export interface ResultOfGetChecksumsResponse {
  ok: boolean;
  data?: GetChecksumsResponse | null;
  error?: Error | null;
}

export interface ResultOfGetComparisonResponse {
  ok: boolean;
  data?: GetComparisonResponse | null;
  error?: Error | null;
}

export interface ResultOfGetCopyResponse {
  ok: boolean;
  data?: GetCopyResponse | null;
  error?: Error | null;
}

export interface ResultOfGetDuplicatesResponse {
  ok: boolean;
  data?: GetDuplicatesResponse | null;
  error?: Error | null;
}

export interface ResultOfGetHealthResponse {
  ok: boolean;
  data?: GetHealthResponse | null;
  error?: Error | null;
}

export interface ResultOfListFolderResponse {
  ok: boolean;
  data?: ListFolderResponse | null;
  error?: Error | null;
}

export interface ResultOfListMemoryPresetsResponse {
  ok: boolean;
  data?: ListMemoryPresetsResponse | null;
  error?: Error | null;
}

export interface ResultOfListOfAddJobsItem {
  ok: boolean;
  data?: AddJobsItem[] | null;
  error?: Error | null;
}

export interface ResultOfListOfDeviceView {
  ok: boolean;
  data?: DeviceView[] | null;
  error?: Error | null;
}

export interface ResultOfListOfFavoriteView {
  ok: boolean;
  data?: FavoriteView[] | null;
  error?: Error | null;
}

export interface ResultOfListOfFormatInfo {
  ok: boolean;
  data?: FormatInfo[] | null;
  error?: Error | null;
}

export interface ResultOfListOfGetCheckedFilesResponse {
  ok: boolean;
  data?: GetCheckedFilesResponse[] | null;
  error?: Error | null;
}

export interface ResultOfListOfListJobsItem {
  ok: boolean;
  data?: ListJobsItem[] | null;
  error?: Error | null;
}

export interface ResultOfListOfListNoRoomItem {
  ok: boolean;
  data?: ListNoRoomItem[] | null;
  error?: Error | null;
}

export interface ResultOfListOfListRecentResponse {
  ok: boolean;
  data?: ListRecentResponse[] | null;
  error?: Error | null;
}

export interface ResultOfListOfListWorkItem {
  ok: boolean;
  data?: ListWorkItem[] | null;
  error?: Error | null;
}

export interface ResultOfListOfOperationView {
  ok: boolean;
  data?: OperationView[] | null;
  error?: Error | null;
}

export interface ResultOfListOfPlaceInfo {
  ok: boolean;
  data?: PlaceInfo[] | null;
  error?: Error | null;
}

export interface ResultOfListOfPreviewCopyPlan {
  ok: boolean;
  data?: PreviewCopyPlan[] | null;
  error?: Error | null;
}

export interface ResultOfListOfPreviewPasteResponse {
  ok: boolean;
  data?: PreviewPasteResponse[] | null;
  error?: Error | null;
}

export interface ResultOfListOfPreviewRemovalPlan {
  ok: boolean;
  data?: PreviewRemovalPlan[] | null;
  error?: Error | null;
}

export interface ResultOfListOfRenameStepView {
  ok: boolean;
  data?: RenameStepView[] | null;
  error?: Error | null;
}

export interface ResultOfListOfShareView {
  ok: boolean;
  data?: ShareView[] | null;
  error?: Error | null;
}

export interface ResultOfListOfSyncStepView {
  ok: boolean;
  data?: SyncStepView[] | null;
  error?: Error | null;
}

export interface ResultOfListOfTargetView {
  ok: boolean;
  data?: TargetView[] | null;
  error?: Error | null;
}

export interface ResultOfListSessionsResponse {
  ok: boolean;
  data?: ListSessionsResponse | null;
  error?: Error | null;
}

export interface ResultOfMeasurePathsResponse {
  ok: boolean;
  data?: MeasurePathsResponse | null;
  error?: Error | null;
}

export interface ResultOfMoveWorkResponse {
  ok: boolean;
  data?: MoveWorkResponse | null;
  error?: Error | null;
}

export interface ResultOfOperationStarted {
  ok: boolean;
  data?: OperationStarted | null;
  error?: Error | null;
}

export interface ResultOfOperationView {
  ok: boolean;
  data?: OperationView | null;
  error?: Error | null;
}

export interface ResultOfPlaceInfo {
  ok: boolean;
  data?: PlaceInfo | null;
  error?: Error | null;
}

export interface ResultOfPreviewFileResponse {
  ok: boolean;
  data?: PreviewFileResponse | null;
  error?: Error | null;
}

export interface ResultOfReadDeviceNoteResponse {
  ok: boolean;
  data?: ReadDeviceNoteResponse | null;
  error?: Error | null;
}

export interface ResultOfRefreshTargetResponse {
  ok: boolean;
  data?: RefreshTargetResponse | null;
  error?: Error | null;
}

export interface ResultOfRemoveHelperResponse {
  ok: boolean;
  data?: RemoveHelperResponse | null;
  error?: Error | null;
}

export interface ResultOfRemoveWorkResponse {
  ok: boolean;
  data?: RemoveWorkResponse | null;
  error?: Error | null;
}

export interface ResultOfRenamePathResponse {
  ok: boolean;
  data?: RenamePathResponse | null;
  error?: Error | null;
}

export interface ResultOfRequeueNoRoomResponse {
  ok: boolean;
  data?: RequeueNoRoomResponse | null;
  error?: Error | null;
}

export interface ResultOfRetryTargetResponse {
  ok: boolean;
  data?: RetryTargetResponse | null;
  error?: Error | null;
}

export interface ResultOfSessionContinuerContinued {
  ok: boolean;
  data?: SessionContinuerContinued | null;
  error?: Error | null;
}

export interface ResultOfSettingsView {
  ok: boolean;
  data?: SettingsView | null;
  error?: Error | null;
}

export interface ResultOfSnapshotView {
  ok: boolean;
  data?: SnapshotView | null;
  error?: Error | null;
}

export interface ResultOfStartRemovalResponse {
  ok: boolean;
  data?: StartRemovalResponse | null;
  error?: Error | null;
}

export interface ResultOfSwitchReaderResponse {
  ok: boolean;
  data?: SwitchReaderResponse | null;
  error?: Error | null;
}

export interface ResultOfToolsInfo {
  ok: boolean;
  data?: ToolsInfo | null;
  error?: Error | null;
}

export interface ResumeJobsRequest {
  ids: string[];
}

export interface RetryJobsRequest {
  ids: string[];
}

export interface RetryTargetResponse {
  copy: number | null;
}

export interface SaveUnfinishedRequest {
  name: string;
  replace?: boolean;
}

export interface SessionContinuerContinued {
  copies: number[];
}

export interface SessionView {
  savedAt: string;
  files: number;
  bytes: number;
  devices: SessionViewDevice[];
}

export interface SessionViewDevice {
  root: string;
  name: string | null;
  files: number;
  bytes: number;
}

export interface SettingsView {
  settings: CopySettings;
  restartRequired: boolean;
}

export interface ShareView {
  path: string;
  isConnected: boolean;
  checkedAt: string | null;
  problem: string | null;
}

export interface SizeEstimate {
  bytes: number;
  isExact: boolean;
}

export interface SkipFoldersRequest {
  paths: string[];
  skip: boolean;
}

export type SmallFileCopy = 'direct' | 'shared';

export interface SnapshotView {
  isPaused: boolean;
  devices: DeviceView[];
  targets: TargetView[];
  readers: SnapshotViewReader[];
  operations: OperationView[];
  ramInUse: number;
  ramCapacity: number;
  machine: SnapshotViewMachineRam;
  faults: number;
}

export interface SnapshotViewHelper {
  volume: string;
  folder: string;
}

export interface SnapshotViewMachineRam {
  total: number;
  free: number | null;
  process: number;
}

export interface SnapshotViewReader {
  id: string;
  volume: string;
  previous: string | null;
  state: ReaderState;
  isPaused: boolean;
  parallel: number;
  filesLeft: number;
  bytesLeft: number;
  filesRead: number;
  bytesRead: number;
  filesTotal: number;
  bytesTotal: number;
  speed: number;
  helpers: SnapshotViewHelper[];
  reading: SnapshotViewReadingNow[];
}

export interface SnapshotViewReadingNow {
  volume: string;
  path: string;
  read: number;
  length: number;
  targets: number[];
}

export type SourceRemoval = 'delete' | 'recycle' | null;

export interface StartRemovalResponse {
  operation: number | null;
  targets: number;
}

export type Stream = string;

export type StructureMode = 'noStructure' | 'preserve' | 'keepFolder' | 'topFolder' | 'onlyFiles' | 'customFolder' | null;

export interface StructureSettings {
  disks?: StructureMode;
  memories?: StructureMode;
  phones?: StructureMode;
  customFolder?: string;
  addDate?: boolean;
  disksInside?: boolean;
  memoriesInside?: boolean;
  phonesInside?: boolean;
}

export type SubtitleMode = 'none' | 'burn' | 'keep';

export interface SubtitleProfile {
  mode?: SubtitleMode;
  languages?: string[] | null;
  style?: SubtitleStyle | null;
}

export interface SubtitleStyle {
  font?: string | null;
  size?: number;
  isBold?: boolean;
  color?: string;
  outlineColor?: string;
  outline?: number;
  margin?: number;
  shadow?: number;
  background?: string | null;
  backgroundOpacity?: number;
}

export interface SubtitleTrack {
  id: string;
  stream: number;
  file: string | null;
  codec: string;
  language: string | null;
  title: string | null;
  isDefault: boolean;
  isForced: boolean;
  isImage: boolean;
}

export interface SwitchReaderRequest {
  folder: string;
  ignoreDates?: boolean;
}

export interface SwitchReaderResponse {
  switched: boolean;
  fromFolder: string;
  toFolder: string;
  files: number;
  bytes: number;
  missing: string[];
}

export type SyncAction = 'leave' | 'copyToRight' | 'copyToLeft' | 'deleteLeft' | 'deleteRight';

export interface SyncFile {
  path: string;
  length: number;
}

export interface SyncFoldersRequest {
  steps: SyncStepView[];
  toTrash?: boolean;
}

export interface SyncMove {
  from: string;
  to: string;
  length: number;
}

export interface SyncStepView {
  path: string;
  action: SyncAction;
}

export type SyncWay = 'toRight' | 'toLeft' | 'both';

export type TargetState = 'idle' | 'copy' | 'queued' | 'paused' | 'done' | 'errors' | 'cancelled' | 'off';

export interface TargetView {
  id: number;
  session: string;
  root: string;
  name: string;
  alias: string | null;
  kind: DeviceKind | null;
  state: TargetState;
  isIsolated: boolean;
  isConnected: boolean;
  isPaused: boolean;
  isPausing: boolean;
  isSlow: boolean;
  priority: number;
  percent: number;
  files: TargetViewFileTotals;
  speed: TargetViewSpeedNow;
  free: number | null;
  freeAfter: number | null;
  bytesLeft: number;
  secondsLeft: number | null;
  ram: TargetViewRamNow;
  copying: TargetViewCopyingFile[];
}

export interface TargetViewCopyingFile {
  id: number;
  path: string;
  written: number;
  length: number;
}

export interface TargetViewFileTotals {
  done: number;
  total: number;
  failed: number;
  skipped: number;
  cancelled: number;
  recopied: number;
  noRoom: number;
  bytesDone: number;
  bytesTotal: number;
  bytesNoRoom: number;
}

export interface TargetViewRamNow {
  inUse: number;
  limit: number;
}

export interface TargetViewSpeedNow {
  average: number;
  current: number;
  secondsWorking: number;
}

export type TextLanguage = 'es' | 'en';

export interface ToolsInfo {
  isReady: boolean;
  version: string | null;
  accelerations: AcceleratedCodec[];
}

export interface UnbufferedSettings {
  internal?: boolean;
  network?: boolean;
  external?: boolean;
  memories?: boolean;
}

export interface UpdateDeviceRequest {
  kind?: DeviceKind | null;
  alias?: string | null;
  visible?: boolean | null;
  canDelete?: boolean | null;
  canMove?: boolean | null;
  readsAhead?: boolean | null;
}

export interface UpdateFavoriteRequest {
  name?: string | null;
  index?: number | null;
}

export interface UpdateReaderRequest {
  parallel: number;
}

export interface UpdateTargetRequest {
  alias?: string | null;
  priority?: number | null;
  writeMode?: WriteMode | null;
}

export type VideoCodec = 'auto' | 'h264' | 'hevc' | 'mpeg4' | 'mpeg2' | 'mpeg1' | 'copy';

export interface VideoProfile {
  codec?: VideoCodec;
  width?: number | null;
  height?: number | null;
  fit?: FrameFit;
  quality?: number;
  kbps?: number | null;
  frameRate?: number | null;
  aspect?: string | null;
  neverRaise?: boolean;
  effort?: Effort;
  acceleration?: Acceleration;
}

export interface VideoTrack {
  stream: number;
  codec: string;
  width: number;
  height: number;
  displayWidth: number;
  frameRate: number;
  kbps: number | null;
  isHdr: boolean;
}

export interface WatchFoldersRequest {
  folders: string[];
}

export interface WatchLiveHappening {
  at: string;
  kind: string;
  text: string;
}

export interface WatchLiveResponse {
  snapshot: SnapshotView | null;
  happened: WatchLiveHappening[];
  changedFolders: string[];
}

export interface Watermark {
  image: string;
  place?: WatermarkPlace;
  margin?: number;
  widthPercent?: number;
  opacity?: number;
  seconds?: number | null;
  effect?: WatermarkEffect;
  effectSeconds?: number;
}

export type WatermarkEffect = 'none' | 'fade' | 'fromLeft' | 'fromRight' | 'fromTop' | 'fromBottom' | 'bounce';

export type WatermarkPlace = 'topLeft' | 'top' | 'topRight' | 'left' | 'center' | 'right' | 'bottomLeft' | 'bottom' | 'bottomRight';

export type WorkKind = 'delete' | 'recycle' | 'copy' | 'move' | 'rename' | 'sync' | 'remove' | 'learn' | 'compare' | 'duplicates' | 'checksums' | 'check';

export type WorkState = 'queued' | 'copying' | 'done' | 'failed' | 'noRoom';

export interface WriteDeviceNoteRequest {
  note: string;
}

export type WriteMode = 'buffered' | 'unbuffered' | null;
