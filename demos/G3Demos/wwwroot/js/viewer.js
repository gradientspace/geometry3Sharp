// Thin rendering layer for the geometry3Sharp demos: all geometry is computed in C#; this file only
// turns vertex / index buffers into three.js objects and draws them. three.js comes from the import map.
import * as THREE from 'three';
import { OrbitControls } from 'three/addons/controls/OrbitControls.js';

let renderer, scene, camera, controls, group, canvasEl;
let wireframe = false, flat = true;
let lastFitKey = null;
let sceneBox = new THREE.Box3();
let clipAxis = '';
let clipFraction = 1.0;
const clipPlane = new THREE.Plane(new THREE.Vector3(0, 0, -1), 1e9);
let checkerTexture = null;

function getCheckerTexture() {
    if (checkerTexture) return checkerTexture;
    const size = 256, cells = 8, step = size / cells;
    const c = document.createElement('canvas');
    c.width = size; c.height = size;
    const ctx = c.getContext('2d');
    for (let y = 0; y < cells; ++y) {
        for (let x = 0; x < cells; ++x) {
            ctx.fillStyle = ((x + y) & 1) === 0 ? '#f8fafc' : '#334155';
            ctx.fillRect(x * step, y * step, step, step);
        }
    }
    // subtle grid lines every 4th cell for UV distortion readability
    ctx.strokeStyle = '#38bdf8';
    ctx.lineWidth = 2;
    ctx.strokeRect(1, 1, size - 2, size - 2);
    checkerTexture = new THREE.CanvasTexture(c);
    checkerTexture.wrapS = THREE.RepeatWrapping;
    checkerTexture.wrapT = THREE.RepeatWrapping;
    checkerTexture.repeat.set(6, 6);
    checkerTexture.colorSpace = THREE.SRGBColorSpace;
    return checkerTexture;
}

export function init(canvas) {
    canvasEl = canvas;
    renderer = new THREE.WebGLRenderer({ canvas, antialias: true, preserveDrawingBuffer: true });
    renderer.setPixelRatio(window.devicePixelRatio || 1);
    renderer.localClippingEnabled = true;
    scene = new THREE.Scene();
    scene.background = new THREE.Color(0xf4f5f7);
    camera = new THREE.PerspectiveCamera(40, 1, 0.01, 1000);
    camera.position.set(3, 2.2, 3.4);
    controls = new OrbitControls(camera, canvas);
    controls.enableDamping = true;
    scene.add(new THREE.HemisphereLight(0xffffff, 0x8890a0, 1.6));
    const sun = new THREE.DirectionalLight(0xffffff, 1.8);
    sun.position.set(3, 5, 4);
    scene.add(sun);
    const back = new THREE.DirectionalLight(0xffffff, 0.6);
    back.position.set(-4, -2, -3);
    scene.add(back);
    group = new THREE.Group();
    scene.add(group);
    const resize = () => {
        const w = canvas.clientWidth || 600, h = canvas.clientHeight || 400;
        renderer.setSize(w, h, false);
        camera.aspect = w / h;
        camera.updateProjectionMatrix();
    };
    new ResizeObserver(() => requestAnimationFrame(resize)).observe(canvas);
    resize();
    const loop = () => { controls.update(); renderer.render(scene, camera); requestAnimationFrame(loop); };
    loop();
    return true;
}

function disposeGroup() {
    for (const o of [...group.children]) {
        group.remove(o);
        o.geometry?.dispose();
        o.material?.dispose();
    }
}

function updateClipPlane() {
    if (!clipAxis || sceneBox.isEmpty()) {
        clipPlane.normal.set(0, 0, -1);
        clipPlane.constant = 1e9;
        return;
    }
    const min = sceneBox.min, max = sceneBox.max;
    const t = Math.max(0, Math.min(1, clipFraction));
    if (clipAxis === 'x') {
        const x = min.x + t * (max.x - min.x);
        clipPlane.normal.set(-1, 0, 0);
        clipPlane.constant = x;
    } else if (clipAxis === 'y') {
        const y = min.y + t * (max.y - min.y);
        clipPlane.normal.set(0, -1, 0);
        clipPlane.constant = y;
    } else {
        const z = min.z + t * (max.z - min.z);
        clipPlane.normal.set(0, 0, -1);
        clipPlane.constant = z;
    }
}

function activeClipPlanes() {
    return clipAxis ? [clipPlane] : [];
}

// meshes: [{ positions: number[] (xyz), indices: number[], colors?: number[] (rgb), uvs?: number[] (uv),
//            color: '#rrggbb', opacity: number, lines: bool, edges: bool, checkerboard?: bool, points?: bool, pointSize?: number }]
// The positions arrive in the demo's frame divided by `scale` (the C# side passes the 2^k scale back out),
// so the camera framing does not jump when only the scale slider moves.
export function setMeshes(meshes, fitKey, fitMode = '3d') {
    disposeGroup();
    const box = new THREE.Box3();
    for (const m of meshes) {
        const g = new THREE.BufferGeometry();
        g.setAttribute('position', new THREE.Float32BufferAttribute(m.positions, 3));
        const hasColors = m.colors && m.colors.length === m.positions.length;
        if (hasColors) {
            g.setAttribute('color', new THREE.Float32BufferAttribute(m.colors, 3));
        }
        if (m.points) {
            const mat = new THREE.PointsMaterial({
                color: hasColors ? 0xffffff : m.color,
                vertexColors: hasColors,
                size: m.pointSize || 0.025,
                sizeAttenuation: true,
                clippingPlanes: activeClipPlanes()
            });
            const pts = new THREE.Points(g, mat);
            group.add(pts);
        } else if (m.lines) {
            const mat = new THREE.LineBasicMaterial({
                color: hasColors ? 0xffffff : m.color,
                vertexColors: hasColors,
                transparent: m.opacity < 1,
                opacity: m.opacity ?? 1,
                clippingPlanes: activeClipPlanes()
            });
            const seg = new THREE.LineSegments(g, mat);
            seg.renderOrder = 2;
            group.add(seg);
        } else {
            g.setIndex(m.indices);
            g.computeVertexNormals();
            const hasUvs = m.uvs && m.uvs.length * 3 === m.positions.length * 2;
            if (hasUvs) {
                g.setAttribute('uv', new THREE.Float32BufferAttribute(m.uvs, 2));
            }
            const transparent = m.opacity < 1;
            const useChecker = Boolean(m.checkerboard && hasUvs);
            const mat = new THREE.MeshStandardMaterial({
                color: (hasColors || useChecker) ? 0xffffff : m.color,
                vertexColors: hasColors,
                map: useChecker ? getCheckerTexture() : null,
                flatShading: flat, wireframe, side: THREE.DoubleSide,
                transparent, opacity: m.opacity, depthWrite: !transparent,
                polygonOffset: true, polygonOffsetFactor: 1, polygonOffsetUnits: 1,
                metalness: 0.0, roughness: 0.75,
                clippingPlanes: activeClipPlanes()
            });
            const mesh = new THREE.Mesh(g, mat);
            group.add(mesh);
            if (!wireframe && m.edges) {
                const wf = new THREE.LineSegments(new THREE.WireframeGeometry(g),
                    new THREE.LineBasicMaterial({
                        color: 0x334155, transparent: true, opacity: 0.25,
                        clippingPlanes: activeClipPlanes()
                    }));
                group.add(wf);
            }
        }
        g.computeBoundingBox();
        if (!g.boundingBox.isEmpty()) box.union(g.boundingBox);
    }
    sceneBox.copy(box);
    updateClipPlane();
    if (fitKey !== lastFitKey && !box.isEmpty()) {
        lastFitKey = fitKey;
        const c = box.getCenter(new THREE.Vector3());
        const r = Math.max(box.getSize(new THREE.Vector3()).length() * 0.5, 1e-9);
        controls.target.copy(c);
        const dir = fitMode === '2d'
            ? new THREE.Vector3(0, 0, 1)
            : new THREE.Vector3(0.62, 0.48, 0.72).normalize();
        camera.position.copy(c).addScaledVector(dir, r * (fitMode === '2d' ? 2.6 : 3.0));
        camera.near = r / 100; camera.far = r * 100;
        camera.updateProjectionMatrix();
    }
    return group.children.length;
}

export function setStyle(isWireframe, isFlat) {
    wireframe = isWireframe; flat = isFlat;
    for (const o of group.children) {
        if (o.isMesh) {
            o.material.wireframe = wireframe;
            o.material.flatShading = flat;
            o.material.needsUpdate = true;
        }
    }
}

export function setClipPlane(axis, fraction) {
    clipAxis = axis || '';
    clipFraction = typeof fraction === 'number' ? fraction : 1.0;
    updateClipPlane();
    const planes = activeClipPlanes();
    for (const o of group.children) {
        if (o.material) {
            o.material.clippingPlanes = planes;
            o.material.needsUpdate = true;
        }
    }
}

export function downloadBytes(filename, mime, bytes) {
    const blob = new Blob([bytes], { type: mime || 'application/octet-stream' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = filename;
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
}
