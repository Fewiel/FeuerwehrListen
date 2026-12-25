"""Baut die Kartendatei (karte.bin) fuer die Fuehrungshilfen aus freien Overture-Kartendaten.

Aufruf (Beispiel):
    pip install pyarrow shapely
    python karte_bauen.py --ort Musterstadt --nachbarn "Nachbarort,Anderer Ort" \
        --lat 51.95 --lon 7.35 --release 2026-12-16.0 --ziel karte.bin

--lat/--lon ist die Ortsmitte; dieselben Werte gehoeren in inhalt.json unter "map".
--release: aktueller Stand von https://docs.overturemaps.org/release/latest/ (alte Staende werden geloescht).
Die geladenen Daten bleiben im Ordner --daten liegen; ein zweiter Lauf laedt nichts neu.

Dateiformat: "KARTE1\\0", dann Zickzack-Varints: Namensliste (Anzahl, je Laenge + UTF-8), Anzahl der
Ebenen, je Ebene Anzahl der Objekte, je Objekt Namensnummer, Anzahl der Linienzuege und je
Linienzug Anzahl der Punkte mit Abstaenden zum Vorpunkt. Einheit 1/5 m, x nach Osten, y nach Sueden.
Gelesen wird es in wwwroot/command-map.js - Reihenfolge der Ebenen dort und hier gleich halten.
"""
import argparse
import collections
import math
import os

import pyarrow.compute as pc
import pyarrow.dataset as ds
import pyarrow.fs as fs
import pyarrow.parquet as pq
import shapely
from shapely import affinity

LAYERS = ['forest', 'housing', 'industry', 'green', 'sport', 'school', 'lake', 'parking', 'stream',
          'rail', 'building', 'track', 'sideRoad', 'road', 'mainRoad', 'border', 'houseNumber', 'farmName']
SOURCES = {'division_area': 'divisions', 'land': 'base', 'land_use': 'base', 'infrastructure': 'base', 'water': 'base',
           'building': 'buildings', 'segment': 'transportation', 'address': 'addresses'}
LAND_USE = {'residential': 'housing', 'commercial': 'industry', 'industrial': 'industry', 'retail': 'industry', 'works': 'industry',
            'park': 'green', 'cemetery': 'green', 'grass': 'green', 'playground': 'green', 'recreation_ground': 'green', 'garden': 'green',
            'pitch': 'sport', 'track': 'sport', 'stadium': 'sport', 'school': 'school', 'kindergarten': 'school'}
ROADS = {'motorway': 'mainRoad', 'trunk': 'mainRoad', 'primary': 'mainRoad', 'secondary': 'mainRoad', 'tertiary': 'road',
         'unclassified': 'sideRoad', 'residential': 'sideRoad', 'living_street': 'sideRoad', 'pedestrian': 'sideRoad'}
UNITS_PER_METER = 5


def load(folder, release, lat, lon, reach):
    """Laedt die Daten rund um die Ortsmitte, je Art eine parquet-Datei."""
    os.makedirs(folder, exist_ok=True)
    options = {'anonymous': True, 'region': 'us-west-2'}
    if os.environ.get('HTTPS_PROXY'):
        options['proxy_options'] = os.environ['HTTPS_PROXY']
    if os.environ.get('SSL_CERT_FILE'):
        options['tls_ca_file_path'] = os.environ['SSL_CERT_FILE']
    dy, dx = reach / 111250, reach / (111320 * math.cos(math.radians(lat)))
    field = pc.field
    near = ((field('bbox', 'xmin') < lon + dx) & (field('bbox', 'xmax') > lon - dx)
            & (field('bbox', 'ymin') < lat + dy) & (field('bbox', 'ymax') > lat - dy))
    s3 = None
    for kind, theme in SOURCES.items():
        target = f'{folder}/{kind}.parquet'
        if os.path.exists(target):
            continue
        s3 = s3 or fs.S3FileSystem(**options)
        table = ds.dataset(f'overturemaps-us-west-2/release/{release}/theme={theme}/type={kind}/', filesystem=s3, format='parquet').to_table(filter=near)
        pq.write_table(table, target)
        print('geladen:', kind, table.num_rows)


def build(folder, town_name, neighbours, lat, lon, buffer):
    kx, ky = 111320 * math.cos(math.radians(lat)), 111250.0

    def meters(geometry):
        return affinity.affine_transform(geometry, [kx, 0, 0, -ky, -lon * kx, lat * ky])

    def rows(kind):
        for row in pq.read_table(f'{folder}/{kind}.parquet').to_pylist():
            yield row, meters(shapely.from_wkb(row['geometry']))

    def name(row):
        return (row.get('names') or {}).get('primary') or ''

    parts = collections.defaultdict(list)
    for row, shape in rows('division_area'):
        if row['subtype'] in ('locality', 'localadmin', 'county') and name(row) in [town_name, *neighbours]:
            parts[name(row)].append(shape)
    missing = {town_name, *neighbours} - set(parts)
    if missing:
        raise SystemExit(f'Keine Grenze gefunden fuer: {", ".join(sorted(missing))}')
    borders = {n: shapely.union_all(p).buffer(0) for n, p in parts.items()}
    town = borders[town_name]  # nur hier Hausnummern und Hofnamen
    area = town.buffer(buffer)
    shapely.prepare(area)
    shapely.prepare(town)

    features, names = collections.defaultdict(list), {'': 0}

    def add(layer, geometry, label='', tolerance=0.0):
        if tolerance:
            geometry = geometry.simplify(tolerance)
        for part in getattr(geometry, 'geoms', [geometry]):
            if part.is_empty:
                continue
            if part.geom_type == 'Polygon':
                lines = [part.exterior.coords] + [i.coords for i in part.interiors]
            elif part.geom_type in ('LineString', 'Point'):
                lines = [part.coords]
            else:
                continue
            points = [[(round(c[0] * UNITS_PER_METER), round(c[1] * UNITS_PER_METER)) for c in line] for line in lines]
            features[layer].append((names.setdefault(label, len(names)), points))

    def polygon(shape):
        return shape.geom_type.endswith('Polygon')

    for row, shape in rows('land'):
        if row['subtype'] == 'forest' and polygon(shape) and area.intersects(shape):
            add('forest', shape.intersection(area), tolerance=2)
    for row, shape in rows('land_use'):
        if not polygon(shape) or not area.intersects(shape):
            continue
        if row['class'] in LAND_USE:
            add(LAND_USE[row['class']], shape.intersection(area), tolerance=1)
        if row['class'] == 'farmyard' and name(row) and town.contains(shape.centroid):
            add('farmName', shape.centroid, name(row))
    for row, shape in rows('infrastructure'):
        if row['class'] == 'parking' and polygon(shape) and area.contains(shape):
            add('parking', shape, tolerance=.4)
    for row, shape in rows('water'):
        if area.intersects(shape) and row['class'] not in ('ditch', 'drain'):
            add('lake' if polygon(shape) else 'stream', shape.intersection(area), name(row), 1)
    for row, shape in rows('building'):
        if area.contains(shape.centroid) and not row['is_underground']:
            add('building', shape, tolerance=.4)
    for row, shape in rows('segment'):
        if area.intersects(shape):
            rail = row['subtype'] == 'rail'
            add('rail' if rail else ROADS.get(row['class'], 'track'), shape.intersection(area), '' if rail else name(row), .5)
    seen = set()
    for row, shape in rows('address'):
        key = (row['street'], row['number'])
        if row['number'] and town.contains(shape) and key not in seen:
            seen.add(key)
            add('houseNumber', shape, row['number'])
    for label, border in borders.items():
        for part in getattr(border, 'geoms', [border]):
            add('border', shapely.LineString(part.exterior.coords).intersection(area), label, 2)
    return features, names


def varint(n):
    n = (-n << 1) - 1 if n < 0 else n << 1
    out = bytearray()
    while n > 127:
        out.append(n & 127 | 128)
        n >>= 7
    out.append(n)
    return bytes(out)


def write(target, features, names):
    out = bytearray(b'KARTE1\0') + varint(len(names))
    for label in names:
        text = label.encode()
        out += varint(len(text)) + text
    out += varint(len(LAYERS))
    for layer in LAYERS:
        out += varint(len(features[layer]))
        for label, lines in features[layer]:
            out += varint(label) + varint(len(lines))
            for line in lines:
                out += varint(len(line))
                px = py = 0
                for x, y in line:
                    out += varint(x - px) + varint(y - py)
                    px, py = x, y
        print(f'{layer:12}{len(features[layer]):7}')
    with open(target, 'wb') as file:
        file.write(out)
    print(f'{target}: {len(out) / 1e6:.1f} MB')


if __name__ == '__main__':
    p = argparse.ArgumentParser(description='Baut die Kartendatei fuer die Fuehrungshilfen.')
    p.add_argument('--ort', required=True, help='eigene Gemeinde, geschrieben wie in OpenStreetMap')
    p.add_argument('--nachbarn', default='', help='Gemeinden, deren Grenzen mit gezeichnet werden, mit Komma getrennt')
    p.add_argument('--lat', type=float, required=True)
    p.add_argument('--lon', type=float, required=True)
    p.add_argument('--umkreis', type=int, default=3000, help='Meter rund um das Gemeindegebiet')
    p.add_argument('--reichweite', type=int, default=20000, help='Meter um die Ortsmitte, fuer die Daten geladen werden')
    p.add_argument('--release', required=True, help='Stand der Overture-Daten')
    p.add_argument('--daten', default='kartendaten')
    p.add_argument('--ziel', default='karte.bin')
    a = p.parse_args()
    load(a.daten, a.release, a.lat, a.lon, a.reichweite)
    write(a.ziel, *build(a.daten, a.ort, [n.strip() for n in a.nachbarn.split(',') if n.strip()], a.lat, a.lon, a.umkreis))
