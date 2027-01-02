import 'package:drift/drift.dart';
import 'package:immich_mobile/constants/constants.dart';
import 'package:immich_mobile/domain/models/asset/base_asset.model.dart';
import 'package:immich_mobile/domain/models/asset_edit.model.dart';
import 'package:immich_mobile/domain/models/exif.model.dart';
import 'package:immich_mobile/domain/models/stack.model.dart';
import 'package:immich_mobile/infrastructure/entities/asset_edit.entity.dart';
import 'package:immich_mobile/infrastructure/entities/exif.entity.dart';
import 'package:immich_mobile/infrastructure/entities/exif.entity.drift.dart';
import 'package:immich_mobile/infrastructure/entities/local_asset.entity.dart';
import 'package:immich_mobile/infrastructure/entities/remote_asset.entity.dart';
import 'package:immich_mobile/infrastructure/entities/remote_asset.entity.drift.dart';
import 'package:immich_mobile/infrastructure/entities/remote_asset_cloud_id.entity.drift.dart';
import 'package:immich_mobile/infrastructure/entities/stack.entity.drift.dart';
import 'package:immich_mobile/infrastructure/repositories/db.repository.dart';
import 'package:immich_mobile/utils/option.dart';
import 'package:maplibre_gl/maplibre_gl.dart';

class RemoteAssetRepository extends DriftDatabaseRepository {
  final Drift _db;

  const RemoteAssetRepository(this._db) : super(_db);

  /// For testing purposes
  Future<List<RemoteAsset>> getSome(String userId) {
    final query = _db.remoteAssetEntity.select()
      ..where(
        (row) =>
            _db.remoteAssetEntity.ownerId.equals(userId) &
            _db.remoteAssetEntity.deletedAt.isNull() &
            _db.remoteAssetEntity.visibility.equalsValue(AssetVisibility.timeline),
      )
      ..orderBy([(row) => OrderingTerm.desc(row.createdAt)])
      ..limit(10);

    return query.map((row) => row.toDto()).get();
  }

  SingleOrNullSelectable<RemoteAsset?> _assetSelectable(String id) {
    final query =
        _db.remoteAssetEntity.select().addColumns([_db.localAssetEntity.id]).join([
            leftOuterJoin(
              _db.remoteAssetCloudIdEntity,
              _db.remoteAssetCloudIdEntity.assetId.equalsExp(_db.remoteAssetEntity.id),
              useColumns: false,
            ),
            leftOuterJoin(
              _db.localAssetEntity,
              _db.remoteAssetEntity.checksum.equalsExp(_db.localAssetEntity.checksum) |
                  _db.remoteAssetCloudIdEntity.cloudId.equalsExp(_db.localAssetEntity.checksum),
              useColumns: false,
            ),
          ])
          ..where(_db.remoteAssetEntity.id.equals(id))
          ..limit(1);

    return query.map((row) {
      final asset = row.readTable(_db.remoteAssetEntity).toDto();
      return asset.copyWith(localId: row.read(_db.localAssetEntity.id));
    });
  }

  Stream<RemoteAsset?> watch(String id) {
    return _assetSelectable(id).watchSingleOrNull();
  }

  Future<RemoteAsset?> get(String id) {
    return _assetSelectable(id).getSingleOrNull();
  }

  Future<RemoteAsset?> getByChecksum(String checksum) {
    final query = _db.remoteAssetEntity.select()..where((row) => row.checksum.equals(checksum));

    return query.map((row) => row.toDto()).getSingleOrNull();
  }

  /// Makes a completed upload visible as a merged local/remote asset without
  /// waiting for the next server synchronization cycle.
  ///
  /// The server remains authoritative: its sync event replaces this minimal
  /// row. Keeping the original checksum as a cloud-id mapping is important for
  /// Storage Saver uploads because their server checksum belongs to the
  /// compressed file rather than to the local original.
  Future<void> registerCompletedUpload({
    required String remoteId,
    required String ownerId,
    required LocalAsset source,
  }) async {
    await _db.transaction(() async {
      await _db
          .into(_db.remoteAssetEntity)
          .insert(
            RemoteAssetEntityCompanion(
              id: Value(remoteId),
              ownerId: Value(ownerId),
              // Original and compressed file checksums can differ. Keep the
              // original in the cloud-id mapping below, never in the unique
              // server-checksum index until an authoritative sync event arrives.
              checksum: Value('$kPendingRemoteChecksumPrefix$remoteId'),
              name: Value(source.name),
              type: Value(source.type),
              createdAt: Value(source.createdAt),
              localDateTime: Value(timelineLocalDateTime(source.createdAt)),
              updatedAt: Value(source.updatedAt),
              uploadedAt: Value(DateTime.now().toUtc()),
              width: Value(source.width),
              height: Value(source.height),
              durationMs: Value(source.durationMs),
              isFavorite: Value(source.isFavorite),
              visibility: const Value(AssetVisibility.timeline),
              isEdited: Value(source.isEdited),
            ),
            mode: InsertMode.insertOrIgnore,
          );

      final checksum = source.checksum;
      if (checksum != null) {
        await _db
            .into(_db.remoteAssetCloudIdEntity)
            .insert(
              RemoteAssetCloudIdEntityCompanion.insert(assetId: remoteId, cloudId: Value(checksum)),
              mode: InsertMode.insertOrIgnore,
            );
      }
    });
  }

  Future<List<RemoteAsset>> getStackChildren(RemoteAsset asset) {
    final stackId = asset.stackId;
    if (stackId == null) {
      return Future.value(const []);
    }

    final query = _db.remoteAssetEntity.select()
      ..where((row) => row.stackId.equals(stackId) & row.id.equals(asset.id).not())
      ..orderBy([(row) => OrderingTerm.desc(row.createdAt)]);

    return query.map((row) => row.toDto()).get();
  }

  Future<ExifInfo?> getExif(String id) {
    return _db.managers.remoteExifEntity
        .filter((row) => row.assetId.id.equals(id))
        .map((row) => row.toDto())
        .getSingleOrNull();
  }

  Future<List<(String, String)>> getPlaces(String userId) {
    final asset = Subquery(
      _db.remoteAssetEntity.select()
        ..where((row) => row.ownerId.equals(userId))
        ..orderBy([(row) => OrderingTerm.desc(row.createdAt)]),
      "asset",
    );

    final query =
        asset.selectOnly().join([
            innerJoin(
              _db.remoteExifEntity,
              _db.remoteExifEntity.assetId.equalsExp(asset.ref(_db.remoteAssetEntity.id)),
              useColumns: false,
            ),
          ])
          ..addColumns([_db.remoteExifEntity.city, _db.remoteExifEntity.assetId])
          ..where(
            _db.remoteExifEntity.city.isNotNull() &
                asset.ref(_db.remoteAssetEntity.deletedAt).isNull() &
                asset.ref(_db.remoteAssetEntity.visibility).equals(AssetVisibility.timeline.index),
          )
          ..groupBy([_db.remoteExifEntity.city])
          ..orderBy([OrderingTerm.asc(_db.remoteExifEntity.city)]);

    return query.map((row) {
      final assetId = row.read(_db.remoteExifEntity.assetId);
      final city = row.read(_db.remoteExifEntity.city);
      return (city!, assetId!);
    }).get();
  }

  Future<void> updateFavorite(List<String> ids, bool isFavorite) {
    return _db.batch((batch) async {
      for (final id in ids) {
        batch.update(
          _db.remoteAssetEntity,
          RemoteAssetEntityCompanion(isFavorite: Value(isFavorite)),
          where: (e) => e.id.equals(id),
        );
      }
    });
  }

  Future<void> updateVisibility(List<String> ids, AssetVisibility visibility) {
    return _db.batch((batch) async {
      for (final id in ids) {
        batch.update(
          _db.remoteAssetEntity,
          RemoteAssetEntityCompanion(visibility: Value(visibility)),
          where: (e) => e.id.equals(id),
        );
      }
    });
  }

  Future<void> trash(List<String> ids) {
    return _db.batch((batch) async {
      for (final id in ids) {
        batch.update(
          _db.remoteAssetEntity,
          RemoteAssetEntityCompanion(deletedAt: Value(DateTime.now())),
          where: (e) => e.id.equals(id),
        );
      }
    });
  }

  Future<void> restoreTrash(List<String> ids) {
    return _db.batch((batch) async {
      for (final id in ids) {
        batch.update(
          _db.remoteAssetEntity,
          const RemoteAssetEntityCompanion(deletedAt: Value(null)),
          where: (e) => e.id.equals(id),
        );
      }
    });
  }

  Future<void> emptyTrash(String ownerId) async {
    await _db.remoteAssetEntity.deleteWhere((t) => t.deletedAt.isNotNull() & t.ownerId.equals(ownerId));
  }

  Future<void> restoreAllTrash(String ownerId) async {
    await (_db.remoteAssetEntity.update()..where((t) => t.deletedAt.isNotNull() & t.ownerId.equals(ownerId))).write(
      const RemoteAssetEntityCompanion(deletedAt: Value(null)),
    );
  }

  Future<void> delete(List<String> ids) {
    return _db.batch((batch) {
      for (final id in ids) {
        batch.deleteWhere(_db.remoteAssetEntity, (row) => row.id.equals(id));
      }
    });
  }

  Future<void> stack(String userId, StackResponse stack) {
    return _db.transaction(() async {
      final stackIds = await _db.managers.stackEntity
          .filter((row) => row.primaryAssetId.isIn(stack.assetIds))
          .map((row) => row.id)
          .get();

      await _db.batch((batch) {
        for (final stackId in stackIds) {
          batch.deleteWhere(_db.stackEntity, (row) => row.id.equals(stackId));
        }
      });

      await _db.batch((batch) {
        final companion = StackEntityCompanion(ownerId: Value(userId), primaryAssetId: Value(stack.primaryAssetId));

        batch.insert(_db.stackEntity, companion.copyWith(id: Value(stack.id)), onConflict: DoUpdate((_) => companion));

        for (final assetId in stack.assetIds) {
          batch.update(
            _db.remoteAssetEntity,
            RemoteAssetEntityCompanion(stackId: Value(stack.id)),
            where: (e) => e.id.equals(assetId),
          );
        }
      });
    });
  }

  Future<void> unStack(List<String> stackIds) {
    return _db.transaction(() async {
      await _db.batch((batch) {
        for (final stackId in stackIds) {
          batch.deleteWhere(_db.stackEntity, (row) => row.id.equals(stackId));
        }
      });

      // TODO: delete this after adding foreign key on stackId
      await _db.batch((batch) {
        for (final stackId in stackIds) {
          batch.update(
            _db.remoteAssetEntity,
            const RemoteAssetEntityCompanion(stackId: Value(null)),
            where: (e) => e.stackId.equals(stackId),
          );
        }
      });
    });
  }

  Future<void> updateDescription(String assetId, String description) async {
    await (_db.remoteExifEntity.update()..where((row) => row.assetId.equals(assetId))).write(
      RemoteExifEntityCompanion(description: Value(description)),
    );
  }

  Future<void> updateRating(String assetId, int? rating) async {
    await (_db.remoteExifEntity.update()..where((row) => row.assetId.equals(assetId))).write(
      RemoteExifEntityCompanion(rating: Value(rating)),
    );
  }

  Future<int> getCount() {
    return _db.managers.remoteAssetEntity.count();
  }

  Future<List<AssetEdit>> getAssetEdits(String assetId) {
    final query = _db.assetEditEntity.select()
      ..where((row) => row.assetId.equals(assetId) & row.action.equals(AssetEditAction.other.index).not())
      ..orderBy([(row) => OrderingTerm.asc(row.sequence)]);
    return query.map((row) => row.toDto()!).get();
  }

  Future<void> update(
    List<String> remoteIds, {
    Option<bool> isFavorite = const .none(),
    Option<AssetVisibility> visibility = const .none(),
    Option<DateTime> createdAt = const .none(),
    String? timeZone,
  }) async {
    if ([isFavorite, visibility, createdAt].every((option) => option.isNone)) {
      return;
    }

    final clock = createdAt.map((instant) => _editedClock(instant, timeZone));
    final companion = RemoteAssetEntityCompanion(
      visibility: visibility.toDriftValue(),
      isFavorite: isFavorite.toDriftValue(),
      createdAt: createdAt.toDriftValue(),
      localDateTime: clock.toDriftValue(),
    );
    return _db.batch((batch) {
      for (final remoteId in remoteIds) {
        batch.update(_db.remoteAssetEntity, companion, where: (e) => e.id.equals(remoteId));
      }
    });
  }

  // TODO(shenlong): remove after action migration
  Future<void> updateLocation(List<String> ids, LatLng location) {
    return _db.batch((batch) async {
      for (final id in ids) {
        batch.update(
          _db.remoteExifEntity,
          RemoteExifEntityCompanion(latitude: Value(location.latitude), longitude: Value(location.longitude)),
          where: (e) => e.assetId.equals(id),
        );
      }
    });
  }

  // The editor sends an instant plus the offset chosen for the picture.
  // Keep the date header in that zone even before the next metadata sync.
  DateTime _editedClock(DateTime value, String? timeZone) {
    final offset = RegExp(r'^UTC([+-])(\d{2}):(\d{2})$').firstMatch(timeZone ?? '');
    if (offset == null) {
      return value.isUtc ? value : timelineLocalDateTime(value);
    }
    final minutes = int.parse(offset[2]!) * 60 + int.parse(offset[3]!);
    return value.toUtc().add(Duration(minutes: offset[1] == '-' ? -minutes : minutes));
  }

  Future<void> updateDateTime(List<String> ids, DateTime dateTime, {String? timeZone}) {
    final clock = _editedClock(dateTime, timeZone);
    return _db.batch((batch) async {
      for (final id in ids) {
        batch.update(
          _db.remoteExifEntity,
          RemoteExifEntityCompanion(
            dateTimeOriginal: Value(dateTime),
            timeZone: timeZone == null ? const Value.absent() : Value(timeZone),
          ),
          where: (e) => e.assetId.equals(id),
        );
        batch.update(
          _db.remoteAssetEntity,
          RemoteAssetEntityCompanion(createdAt: Value(dateTime), localDateTime: Value(clock)),
          where: (e) => e.id.equals(id),
        );
      }
    });
  }
}
