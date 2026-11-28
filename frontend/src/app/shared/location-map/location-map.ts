import { AfterViewInit, Component, DestroyRef, ElementRef, inject, input, model, effect, signal, viewChild } from '@angular/core';
import type * as Leaflet from 'leaflet';

export interface MapPoint { latitude: number; longitude: number }

@Component({
  selector: 'sl-location-map',
  template: `
    <div #canvas class="map" role="region" [attr.aria-label]="label()"></div>
    @if (error()) { <small role="status">{{ error() }}</small> }
    @if (!readOnly()) {
      <div class="controls"><button type="button" (click)="useCenter()" [disabled]="!ready()">Pin map centre</button>
        <small>{{ point() ? point()!.latitude.toFixed(5) + ', ' + point()!.longitude.toFixed(5) : 'Click the map to place a pin.' }}</small></div>
      @if (!point() && locationMessage()) {
        <small role="status">{{ locationMessage() }}</small>
        @if (canRetryLocation()) { <button type="button" (click)="centreOnDevice()">Use my location</button> }
      }
    }
  `,
  styles: [`:host{display:block}.map{height:clamp(210px,35vh,340px);border-radius:.7rem;isolation:isolate}
    .controls{display:flex;gap:.8rem;align-items:center;flex-wrap:wrap;margin:.5rem 0}.controls button{width:auto}`]
})
export class LocationMap implements AfterViewInit {
  readonly point = model<MapPoint | null>(null);
  readonly readOnly = input(false);
  readonly label = input('Location map');
  readonly radius = input(0);
  readonly ready = signal(false);
  readonly error = signal('');
  readonly locationMessage = signal('');
  readonly canRetryLocation = signal(false);
  private readonly canvas = viewChild.required<ElementRef<HTMLDivElement>>('canvas');
  private readonly destroyRef = inject(DestroyRef);
  private lib?: typeof Leaflet;
  private map?: Leaflet.Map;
  private marker?: Leaflet.Marker;
  private circle?: Leaflet.Circle;

  constructor() {
    effect(() => {
      const point = this.point();
      const radius = this.radius();
      if (!this.ready() || !this.map || !this.lib) return;
      this.circle?.remove();
      if (!point) {
        this.marker?.remove();
        this.marker = undefined;
        return;
      }
      const position: Leaflet.LatLngTuple = [point.latitude, point.longitude];
      if (this.marker) this.marker.setLatLng(position);
      else {
        const icon = this.lib.divIcon({className: 'campus-pin', iconSize: [20, 20], iconAnchor: [10, 10]});
        this.marker = this.lib.marker(position, {icon, draggable: !this.readOnly(), title: this.label()}).addTo(this.map);
        this.marker.on('dragend', () => this.choose(this.marker!.getLatLng()));
      }
      if (radius > 0) this.circle = this.lib.circle(position, {radius, interactive: false, weight: 1}).addTo(this.map);
    });
    this.destroyRef.onDestroy(() => this.map?.remove());
  }

  async ngAfterViewInit() {
    try {
      const [library, config] = await Promise.all([import('leaflet').then(module => module.default), fetch('campus-map.json').then(response => response.json())]);
      if (this.destroyRef.destroyed) return;
      this.lib = library;
      const initial = this.point() ?? config;
      this.map = library.map(this.canvas().nativeElement, {scrollWheelZoom: false})
        .setView([initial.latitude, initial.longitude], config.zoom);
      library.tileLayer(config.tileUrl, {maxZoom: 19, attribution: '© <a href="https://www.openstreetmap.org/copyright">OpenStreetMap contributors</a>'})
        .addTo(this.map);
      if (!this.readOnly()) this.map.on('click', event => this.choose(event.latlng));
      this.ready.set(true);
      if (!this.readOnly() && !this.point()) this.centreOnDevice();
    } catch {
      this.error.set('The map could not be loaded. Reload the page to retry.');
    }
  }

  useCenter() { if (this.map) this.choose(this.map.getCenter()); }

  centreOnDevice() {
    const map = this.map;
    if (!map || this.point() || this.readOnly()) return;
    this.canRetryLocation.set(false);
    if (!window.isSecureContext || !('geolocation' in navigator)) {
      this.locationMessage.set('Device location is unavailable here. Choose a point on the map.');
      return;
    }

    this.locationMessage.set('Finding your location…');
    // Keep the user's view if they pan or zoom while the browser is asking for permission.
    let moved = false;
    const onMove = () => { moved = true; };
    map.once('movestart', onMove);
    navigator.geolocation.getCurrentPosition(position => {
      map.off('movestart', onMove);
      if (this.destroyRef.destroyed) return;
      this.locationMessage.set('');
      if (!moved && !this.point()) map.panTo([position.coords.latitude, position.coords.longitude], {animate: false});
    }, error => {
      map.off('movestart', onMove);
      if (this.destroyRef.destroyed) return;
      this.locationMessage.set(error.code === 1
        ? 'Location access is off. Choose a point manually or allow location in your browser.'
        : 'Could not find your location. Choose a point manually or try again.');
      this.canRetryLocation.set(true);
    }, {timeout: 10000, maximumAge: 60000});
  }

  private choose(position: Leaflet.LatLng) {
    const wrapped = position.wrap();
    this.point.set({latitude: Number(wrapped.lat.toFixed(6)), longitude: Number(wrapped.lng.toFixed(6))});
  }
}
