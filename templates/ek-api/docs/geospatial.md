# Places and maps

Places are named points on the map (a depot, a customer, a charging station), stored with PostGIS
and queried by distance and by map area. The code is in `Features/Places`.

| Endpoint | Does |
| --- | --- |
| `POST /v1/places` | Adds a place: `{ "name": "Depot", "latitude": 41.0082, "longitude": 28.9784 }` |
| `GET`, `PUT`, `DELETE /v1/places/{id}` | Reads, renames or moves, deletes a place |
| `GET /v1/places/nearby?latitude=&longitude=&radiusMeters=&limit=` | Places within the radius (1 km by default, 50 km at most), nearest first, each with its distance in metres |
| `GET /v1/places/area?south=&west=&north=&east=` | The places inside a map's visible area, as GeoJSON (`application/geo+json`), up to 1,000 |

Places are shared by everyone who may call the API (within an organization, with organizations):
they are reference data, not a user's own records. Add an owner, as notes have, if yours are not.

## How it is stored

`Place.Location` is a NetTopologySuite `Point`, mapped by the Npgsql plugin to a PostGIS
`geography(point, 4326)` column with a GiST index. Points are longitude (X) first, then latitude
(Y), in WGS 84, the system GPS uses; `PlaceEndpoints.PointAt` builds them so the order is never
swapped by hand.

`geography`, not `geometry`: distances and radii are in metres along the curved earth, wherever the
places are. `geometry` measures in degrees on a flat plane, which is wrong by a different amount
at every latitude. It is a little slower, which matters only at many millions of rows.

LINQ turns into PostGIS functions that use the index:

```csharp
db.Places
    .Where(place => place.Location.IsWithinDistance(point, radius)) // ST_DWithin: index lookup
    .OrderBy(place => place.Location.Distance(point))               // ST_Distance on the few found
```

Places live in their own context, `PlacesDbContext`, with its own migrations
(`Data/Migrations/Places`), because PostGIS types exist only where the extension is installed. The
first migration runs `CREATE EXTENSION postgis`, so the database must be an image that ships it:
<!--#if (UseTimeseries) -->
compose, Aspire and the tests use `timescale/timescaledb-ha`, which has PostGIS and TimescaleDB.
<!--#else -->
compose, Aspire and the tests use `postgis/postgis`. A managed PostgreSQL (Azure, AWS, Google) has
PostGIS available; allow the extension there.
<!--#endif -->

## GeoJSON

The area endpoint answers a FeatureCollection (RFC 7946) that Leaflet, MapLibre and OpenLayers draw
as it is:

```json
{ "type": "FeatureCollection", "features": [
  { "type": "Feature", "id": "…", "geometry": { "type": "Point", "coordinates": [28.9784, 41.0082] },
    "properties": { "name": "Depot" } } ] }
```

The records are written out by hand (`PlaceGeoJson`), not with a GeoJSON serializer package: the
shape is small and fixed, and it shows in OpenAPI.

An area across the 180th meridian (the Pacific) is two boxes; ask for each side.
