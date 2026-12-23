import 'api.dart';
import 'models.dart';

class AssetFilter {
  const AssetFilter({
    this.search = '',
    this.statusId,
    this.categoryId,
    this.locationId,
    this.departmentId,
    this.custodianId,
    this.archived = false,
    this.sort = 'tag',
    this.descending = false,
  });
  final String search;
  final String? statusId, categoryId, locationId, departmentId, custodianId;
  final bool archived;
  final String sort;
  final bool descending;

  AssetFilter copy({
    String? search,
    (String?,)? status,
    (String?,)? category,
    (String?,)? location,
    (String?,)? department,
    bool? archived,
    String? sort,
    bool? descending,
  }) => AssetFilter(
    search: search ?? this.search,
    statusId: status == null ? statusId : status.$1,
    categoryId: category == null ? categoryId : category.$1,
    locationId: location == null ? locationId : location.$1,
    departmentId: department == null ? departmentId : department.$1,
    custodianId: custodianId,
    archived: archived ?? this.archived,
    sort: sort ?? this.sort,
    descending: descending ?? this.descending,
  );

  Json toJson() => {
    'search': search,
    'statusId': statusId,
    'categoryId': categoryId,
    'locationId': locationId,
    'departmentId': departmentId,
    'custodianId': custodianId,
    'archived': archived,
    'sort': sort,
    'descending': descending,
  };

  factory AssetFilter.fromJson(Json j) => AssetFilter(
    search: j['search'] ?? '',
    statusId: j['statusId'],
    categoryId: j['categoryId'],
    locationId: j['locationId'],
    departmentId: j['departmentId'],
    custodianId: j['custodianId'],
    archived: j['archived'] ?? false,
    sort: j['sort'] ?? 'tag',
    descending: j['descending'] ?? false,
  );
}

class ScanMatch {
  const ScanMatch(this.matchedBy, this.assets);
  final String? matchedBy;
  final List<AssetRow> assets;
}

/// The asset register, wherever it lives. Shared mode uses the customer's API; a standalone version will keep a local
/// database behind this same interface, so screens never know which one they are using.
abstract interface class AssetRepository {
  Future<Paged<AssetRow>> search(AssetFilter filter, {int page = 1, int pageSize = 100});
  Future<AssetFull> get(String id);
  Future<List<HistoryEntry>> history(String id);
  Future<ScanMatch> scan(String code);
  Future<String> create(Json input);
  Future<void> update(String id, int version, Json input);
  Future<void> changeStatus(AssetRow asset, String statusId, String? reason);
  Future<void> assign(AssetRow asset, String personId, String? reason);
  Future<void> giveBack(AssetRow asset, String? locationId, String? reason);
  Future<void> setArchived(AssetRow asset, bool archived);
  Future<void> editMany(List<AssetRow> assets, Json changes);
}

class RemoteAssets implements AssetRepository {
  const RemoteAssets(this.api);
  final ApiClient api;

  @override
  Future<Paged<AssetRow>> search(AssetFilter filter, {int page = 1, int pageSize = 100}) async =>
      Paged.of(await api.get('/api/assets', {...filter.toJson(), 'page': page, 'pageSize': pageSize}), AssetRow.new);
  @override
  Future<AssetFull> get(String id) async => AssetFull(await api.get('/api/assets/$id'));
  @override
  Future<List<HistoryEntry>> history(String id) async => listOf(await api.get('/api/assets/$id/history'), HistoryEntry.new);
  @override
  Future<ScanMatch> scan(String code) async {
    final json = await api.post('/api/assets/scan', {'code': code}) as Json;
    return ScanMatch(json['matchedBy'], listOf(json['assets'], AssetRow.new));
  }

  @override
  Future<String> create(Json input) async => (await api.post('/api/assets', input))['id'];
  @override
  Future<void> update(String id, int version, Json input) => api.put('/api/assets/$id', input, version);
  @override
  Future<void> changeStatus(AssetRow asset, String statusId, String? reason) =>
      api.post('/api/assets/${asset.id}/status', {'statusId': statusId, 'reason': reason}, asset.version);
  @override
  Future<void> assign(AssetRow asset, String personId, String? reason) =>
      api.post('/api/assets/${asset.id}/assign', {'custodianId': personId, 'reason': reason}, asset.version);
  @override
  Future<void> giveBack(AssetRow asset, String? locationId, String? reason) =>
      api.post('/api/assets/${asset.id}/return', {'locationId': locationId, 'reason': reason}, asset.version);
  @override
  Future<void> setArchived(AssetRow asset, bool archived) =>
      api.post('/api/assets/${asset.id}/${archived ? 'archive' : 'restore'}', null, asset.version);
  @override
  Future<void> editMany(List<AssetRow> assets, Json changes) => api.post('/api/assets/bulk', {
    'assets': [
      for (final a in assets) {'id': a.id, 'version': a.version},
    ],
    ...changes,
  });
}
