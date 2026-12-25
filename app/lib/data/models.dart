import 'api.dart';

// Typed views over the server's JSON. They cost nothing at runtime and ignore fields added by newer servers.

List<T> listOf<T>(dynamic json, T Function(Json) make) => [for (final item in json as List) make(item as Json)];

class Paged<T> {
  const Paged(this.items, this.total);
  factory Paged.of(dynamic json, T Function(Json) make) => Paged(listOf((json as Json)['items'], make), json['total'] as int);
  final List<T> items;
  final int total;
}

extension type AssetRow(Json j) {
  String get id => j['id'];
  int get version => j['version'];
  String get tag => j['tag'];
  String get name => j['name'];
  String get categoryId => j['categoryId'];
  String get category => j['category'];
  String get statusId => j['statusId'];
  String get status => j['status'];
  String get statusKind => j['statusKind'];
  String get condition => j['condition'];
  String? get manufacturer => j['manufacturer'];
  String? get model => j['model'];
  String? get serialNumber => j['serialNumber'];
  String? get locationId => j['locationId'];
  String? get location => j['location'];
  String? get departmentId => j['departmentId'];
  String? get department => j['department'];
  String? get custodianId => j['custodianId'];
  String? get custodian => j['custodian'];
  String? get warrantyExpiry => j['warrantyExpiry'];
  String get updatedAt => j['updatedAt'];
  bool get isArchived => j['isArchived'];

  /// The main photo. Null when there is none, or the server is older than this app.
  String? get photoId => j['photoId'];
}

extension type AssetFull(Json j) {
  AssetRow get row => AssetRow(j['summary']);
  String? get description => j['description'];
  String? get notes => j['notes'];
  String? get parentId => j['parentId'];
  String? get purchaseDate => j['purchaseDate'];
  num? get purchasePrice => j['purchasePrice'];
  String? get currency => j['currency'];
  String? get supplierId => j['supplierId'];
  String? get supplier => j['supplier'];
  List<FieldValue> get fields => listOf(j['fields'], FieldValue.new);
  List<AssetRow> get children => listOf(j['children'], AssetRow.new);
}

extension type FieldValue(Json j) {
  String get fieldId => j['fieldId'];
  String get name => j['name'];
  String get type => j['type'];
  String get value => j['value'];
}

/// A location, department, category or supplier.
extension type Node(Json j) {
  String get id => j['id'];
  int get version => j['version'];
  String get name => j['name'];
  String? get parentId => j['parentId'];
  bool get isActive => j['isActive'];
  String? get kind => j['kind'];
}

extension type Status(Json j) {
  String get id => j['id'];
  int get version => j['version'];
  String get name => j['name'];
  String get kind => j['kind'];
  int get sortOrder => j['sortOrder'];
  bool get isActive => j['isActive'];
}

extension type CustomField(Json j) {
  String get id => j['id'];
  int get version => j['version'];
  String get name => j['name'];
  String get type => j['type'];
  String? get categoryId => j['categoryId'];
  List<String> get options => (j['options'] as List).cast();
  bool get isRequired => j['isRequired'];
  bool get isUnique => j['isUnique'];
  bool get isActive => j['isActive'];
}

extension type Person(Json j) {
  String get id => j['id'];
  int get version => j['version'];
  String get name => j['name'];
  String? get email => j['email'];
  String? get externalId => j['externalId'];
  String? get departmentId => j['departmentId'];
  bool get isActive => j['isActive'];

  /// Kept up to date from Entra ID. Missing on older servers and in a standalone register.
  bool get fromDirectory => j['fromDirectory'] == true;
}

extension type HistoryEntry(Json j) {
  String get at => j['at'];
  String get actor => j['actor'];
  String get action => j['action'];
  String? get changes => j['changes'];
  String? get source => j['source'];
}

extension type Attachment(Json j) {
  String get id => j['id'];
  int get version => j['version'];
  String get kind => j['kind'];
  String? get caption => j['caption'];
  String get fileName => j['fileName'];
  bool get hasThumbnail => j['hasThumbnail'];
  String? get addedBy => j['addedBy'];
  String get createdAt => j['createdAt'];
}

extension type CurrentUser(Json j) {
  String get displayName => j['displayName'];
  String get role => j['role'];
  String? get departmentScopeId => j['departmentScopeId'];
  List<String> get permissions => (j['permissions'] as List).cast();
}

extension type Counted(Json j) {
  String get name => j['name'];
  int get count => j['count'];
  String? get id => j['id'];
}

extension type Reminder(Json j) {
  String get type => j['type'];
  String? get assetId => j['assetId'];
  String? get assetTag => j['assetTag'];
  String get title => j['title'];
  String get due => j['due'];
  bool get isOverdue => j['isOverdue'];
}

extension type Progress(Json j) {
  int get expected => j['expected'];
  int get verified => j['verified'];
  int get remaining => j['remaining'];
  int get locationDiscrepancies => j['locationDiscrepancies'];
  int get conditionChanges => j['conditionChanges'];
  int get unexpected => j['unexpected'];
  int get unknown => j['unknown'];
  num get percent => j['percentComplete'];
}

extension type Stocktake(Json j) {
  String get id => j['id'];
  int get version => j['version'];
  String get name => j['name'];
  String get status => j['status'];
  String? get location => j['location'];
  String? get department => j['department'];
  String? get category => j['category'];
  Progress get progress => Progress(j['progress']);
}

extension type StocktakeItem(Json j) {
  String get id => j['id'];
  String? get assetId => j['assetId'];
  String? get tag => j['tag'];
  String? get name => j['name'];
  String? get code => j['code'];
  String get outcome => j['outcome'];
  String? get expectedLocation => j['expectedLocation'];
  String? get foundLocation => j['foundLocation'];
  String? get expectedCondition => j['expectedCondition'];
  String? get foundCondition => j['foundCondition'];
  String? get note => j['note'];
  String? get countedAt => j['countedAt'];
  String get resolution => j['resolution'];
}

extension type Loan(Json j) {
  String get id => j['id'];
  int get version => j['version'];
  String get status => j['status'];
  bool get isOverdue => j['isOverdue'];
  String get assetId => j['assetId'];
  String get assetTag => j['assetTag'];
  String get assetName => j['assetName'];
  String get person => j['person'];
  String get from => j['from'];
  String get due => j['due'];
  String? get note => j['note'];
  String? get lentAt => j['lentAt'];
  String? get confirmedAt => j['confirmedAt'];
  String? get returnedAt => j['returnedAt'];
}

extension type ChecklistItem(Json j) {
  String get id => j['id'];
  String get description => j['description'];
  String? get categoryId => j['categoryId'];
  String? get assetId => j['assetId'];
  String? get assetTag => j['assetTag'];
  bool get isDone => j['isDone'];
  String? get skipReason => j['skipReason'];
  String? get doneBy => j['doneBy'];
}

extension type Checklist(Json j) {
  String get id => j['id'];
  String get kind => j['kind'];
  String get status => j['status'];
  String get person => j['person'];
  String get title => j['title'];
  String? get due => j['due'];

  /// Only lists say this.
  bool get isOverdue => j['isOverdue'] ?? false;
  int get done => j['done'];
  int get total => j['total'];
  List<ChecklistItem> get items => listOf(j['items'], ChecklistItem.new);
}

extension type Kit(Json j) {
  String get id => j['id'];
  int get version => j['version'];
  String get name => j['name'];
  List<Json> get items => (j['items'] as List).cast();
}

extension type Plan(Json j) {
  String get id => j['id'];
  int get version => j['version'];
  String get assetId => j['assetId'];
  String get assetTag => j['assetTag'];
  String get assetName => j['assetName'];
  String get kind => j['kind'];
  String get name => j['name'];
  String get nextDue => j['nextDue'];
  bool get isOverdue => j['isOverdue'];
  int? get intervalMonths => j['intervalMonths'];
  String? get supplier => j['supplier'];
  bool get isActive => j['isActive'] ?? true;
}

extension type Job(Json j) {
  String get id => j['id'];
  int get version => j['version'];
  String get assetId => j['assetId'];
  String get assetTag => j['assetTag'];
  String get assetName => j['assetName'];
  String get kind => j['kind'];
  String get status => j['status'];
  String get title => j['title'];
  String? get supplier => j['supplier'];
  String? get notes => j['notes'];
  String? get openedAt => j['openedAt'];
  String? get reference => j['reference'];
  String? get validUntil => j['validUntil'];
  String? get completedOn => j['completedOn'];
  String? get outcome => j['outcome'];
  num? get cost => j['cost'];
  String? get currency => j['currency'];
}

extension type Report(Json j) {
  String get slug => j['slug'];
  String get name => j['name'];
  String? get description => j['description'];
  bool get isBuiltIn => j['isBuiltIn'];
  bool get isEnabled => j['isEnabled'];
  bool get needsApproval => j['needsApproval'];
  String get contentHash => j['contentHash'];
  List<ReportParameter> get parameters => listOf(j['parameters'], ReportParameter.new);
  List<String> get problems => (j['problems'] as List).cast();
}

extension type ReportParameter(Json j) {
  String get name => j['name'];
  String get label => j['label'];
  String get type => j['type'];
  String? get initial => j['default'];
  bool get required => j['required'];
}

extension type LabelTemplate(Json j) {
  String get id => j['id'];
  int get version => j['version'];
  Json get template => j['template'];
  String get name => template['name'];
}
