// TCF 预览页：只接收宿主经 ExecuteScriptAsync 推进来的内容，不向宿主回传任何消息。
// svg/html 轻量常驻；three.js 与 GLTFLoader 只在 gltf 目标上按需动态加载（import map 见 viewer.html）。
(() => {
  const svg = document.getElementById('tcf-svg');
  const html = document.getElementById('tcf-html');
  const canvas = document.getElementById('tcf-canvas');
  const msg = document.getElementById('tcf-msg');
  let view = null;          // three 视图（首次 gltf 时创建，之后复用）
  let state = 'idle';       // idle | loading | ready | error: …

  // 页面结构与每次 show* 的异常都记在窗口上：宿主经 TargetPreviewDiagnostics / TargetPreviewEval
  // 一次取回，不再只靠 ExecuteScriptAsync 的成功与否（缺 #tcf-msg 曾让 svg 预览空白了 4 个版本）。
  window.__tcfLastError = null;
  const missing = [['tcf-svg', svg], ['tcf-html', html], ['tcf-canvas', canvas], ['tcf-msg', msg]]
    .filter(([, el]) => !el).map(([id]) => '#' + id);
  if (missing.length) {
    window.__tcfLastError = '预览页结构不完整，缺少 ' + missing.join(' / ');
    console.error(window.__tcfLastError);
    return;
  }

  function show(el) {
    for (const n of [svg, html, canvas]) n.style.display = n === el ? 'block' : 'none';
    if (el !== canvas) msg.style.display = 'none';
  }

  // 包一层：异常不再被 ExecuteScriptAsync 吞掉——记进 __tcfLastError、显示在覆盖层并继续抛给宿主。
  function guard(name, fn) {
    window.__tcfLastError = null;
    try {
      fn();
    } catch (e) {
      window.__tcfLastError = name + ': ' + ((e && e.stack) || (e && e.message) || e);
      if (msg) say(window.__tcfLastError);
      console.error(window.__tcfLastError);
      throw e;
    }
  }

  function say(text) {
    msg.textContent = text || '';
    msg.style.display = text ? 'block' : 'none';
  }

  async function ensureView() {
    if (view) return view;
    const THREE = await import('three');
    const { GLTFLoader } = await import('three/addons/loaders/GLTFLoader.js');
    const { OrbitControls } = await import('three/addons/controls/OrbitControls.js');
    const renderer = new THREE.WebGLRenderer({ canvas, antialias: true });
    renderer.setPixelRatio(window.devicePixelRatio || 1);
    renderer.toneMapping = THREE.ACESFilmicToneMapping;
    renderer.toneMappingExposure = 1.1;
    const scene = new THREE.Scene();
    scene.background = new THREE.Color('#eef0f2');
    scene.add(new THREE.HemisphereLight(0xffffff, 0x444444, 1.6));
    const sun = new THREE.DirectionalLight(0xffffff, 2.4);
    sun.position.set(3, 5, 4);
    scene.add(sun);
    // 金属 / 玻璃材质没有环境贴图就是一片平色：从六个明暗不同的自发光面
    // 生成 PMREM 环境，让 metallic 表面有镜面反射结构（无外部资源，纯代码）。
    try {
      const pmrem = new THREE.PMREMGenerator(renderer);
      const envScene = new THREE.Scene();
      const box = new THREE.BoxGeometry(2, 2, 2);
      const mats = [
        new THREE.MeshBasicMaterial({ color: 0x222228 }),
        new THREE.MeshBasicMaterial({ color: 0xccccdd }),
        new THREE.MeshBasicMaterial({ color: 0x8a8a9a }),
        new THREE.MeshBasicMaterial({ color: 0x111115 }),
        new THREE.MeshBasicMaterial({ color: 0xffffff }),
        new THREE.MeshBasicMaterial({ color: 0x33333a }),
      ];
      envScene.add(new THREE.Mesh(box, mats));
      scene.environment = pmrem.fromScene(envScene, 0.04).texture;
      pmrem.dispose();
    } catch (e) {
      console.warn('envmap 生成失败，沿用无环境贴图：' + (e && e.message));
    }
    const camera = new THREE.PerspectiveCamera(45, 1, 0.01, 10000);
    const controls = new OrbitControls(camera, canvas);
    controls.enableDamping = true;
    const resize = () => {
      const w = canvas.clientWidth || 1;
      const h = canvas.clientHeight || 1;
      renderer.setSize(w, h, false);
      camera.aspect = w / h;
      camera.updateProjectionMatrix();
    };
    new ResizeObserver(resize).observe(canvas);
    resize();
    renderer.setAnimationLoop(() => {
      if (canvas.style.display === 'none') return;
      controls.update();
      renderer.render(scene, camera);
    });
    view = { THREE, scene, camera, controls, renderer, loader: new GLTFLoader(), model: null, url: '' };
    return view;
  }

  // 取景：把模型包围盒放进视锥，作为覆盖层里 camera 的初始值。
  function frame(v, object) {
    const box = new v.THREE.Box3().setFromObject(object);
    if (box.isEmpty()) return;
    const center = box.getCenter(new v.THREE.Vector3());
    const radius = box.getSize(new v.THREE.Vector3()).length() / 2 || 1;
    const distance = radius / Math.sin((v.camera.fov * Math.PI) / 360) * 1.15;
    v.camera.position.copy(center).add(new v.THREE.Vector3(0.6, 0.4, 1).normalize().multiplyScalar(distance));
    v.camera.near = Math.max(distance / 1000, 0.001);
    v.camera.far = distance * 100;
    v.camera.updateProjectionMatrix();
    v.controls.target.copy(center);
    v.controls.update();
  }

  const r3 = (x) => [x.x, x.y, x.z];
  const r4 = (x) => [x.x, x.y, x.z, x.w];

  window.tcf = {
    showSvg(base64) {
      guard('showSvg', () => {
        show(svg);
        svg.src = 'data:image/svg+xml;base64,' + base64;
      });
    },

    showHtml(url) {
      guard('showHtml', () => {
        show(html);
        html.src = url;
      });
    },

    // 单文件 html 的内存态预览：内容直接进 srcdoc，不读磁盘、不需要 URL 拦截
    showHtmlInline(text) {
      guard('showHtmlInline', () => {
        show(html);
        html.srcdoc = text == null ? '' : String(text);
      });
    },

    // 加载资产（只读）并把覆盖层叠加留到 applyOverlay；异步结果看 sceneState。
    showGltf(url) {
      guard('showGltf', () => {
        show(canvas);
        say('');
        state = 'loading';
        ensureView().then(async (v) => {
        if (v.url === url) { state = 'ready'; return; }
        if (v.model) v.scene.remove(v.model);
        v.model = null;
        v.url = '';
        const gltf = await v.loader.loadAsync(url);
        v.model = gltf.scene;
        v.scene.add(v.model);
        frame(v, v.model);
        v.url = url;
        // 覆盖层是唯一真相：每次叠加前先回到刚加载时的基线，删掉的条目也能复原
        v.baseline = JSON.parse(window.tcf.dumpScene());
        state = 'ready';
      }).catch((e) => {
        state = 'error: ' + ((e && e.message) || e);
        window.__tcfLastError = 'showGltf: ' + ((e && e.stack) || (e && e.message) || e);
        say(state.slice(7));
      });
      });
    },

    get sceneState() {
      return state;
    },

    // 首开 dump：全量节点骨架（路径 + 名称 + TRS + 可见性）、材质、相机、背景。
    dumpScene() {
      const v = view;
      if (!v || !v.model) return '';
      const nodes = [];
      const walk = (o, path) => {
        o.userData.tcfPath = path;
        nodes.push({
          path,
          name: o.name || '',
          position: r3(o.position),
          rotation: r4(o.quaternion),
          scale: r3(o.scale),
          visible: o.visible
        });
        o.children.forEach((c, i) => walk(c, path + '/' + i));
      };
      walk(v.model, '0');
      const materials = [];
      const seen = new Set();
      v.model.traverse((o) => {
        const list = o.material ? (Array.isArray(o.material) ? o.material : [o.material]) : [];
        for (const m of list) {
          // 材质按名称寻址：没名字的材质无法在覆盖层里单独指定，不列进骨架
          if (!m.name || seen.has(m.name)) continue;
          seen.add(m.name);
          const e = { name: m.name };
          if (m.color) e.color = '#' + m.color.getHexString();
          if (typeof m.opacity === 'number') e.opacity = m.opacity;
          if (typeof m.wireframe === 'boolean') e.wireframe = m.wireframe;
          materials.push(e);
        }
      });
      return JSON.stringify({
        version: 1,
        asset: decodeURIComponent(new URL(v.url).pathname.replace(/^\//, '')),
        background: '#' + v.scene.background.getHexString(),
        camera: { position: r3(v.camera.position), target: r3(v.controls.target) },
        nodes,
        materials
      }, null, 2);
    },

    // 覆盖层叠加（每次缓冲改动都调）：按 path 优先、name 兜底找节点。
    applyOverlay(json) {
      const v = view;
      if (!v || !v.model) return 'no-scene';
      let ov;
      try { ov = JSON.parse(json); } catch (e) { return 'bad-json: ' + e.message; }
      const byPath = new Map();
      const byName = new Map();
      v.model.traverse((o) => {
        if (o.userData.tcfPath) byPath.set(o.userData.tcfPath, o);
        if (o.name) byName.set(o.name, o);
      });
      // 覆盖层是唯一真相：先回到基线，再叠加（删掉的条目也能复原）
      if (v.baseline) {
        for (const n of v.baseline.nodes || []) {
          const o = byPath.get(n.path);
          if (!o) continue;
          o.position.fromArray(n.position);
          o.quaternion.fromArray(n.rotation);
          o.scale.fromArray(n.scale);
          o.visible = n.visible;
        }
        const base = new Map();
        v.model.traverse((o) => {
          const list = o.material ? (Array.isArray(o.material) ? o.material : [o.material]) : [];
          for (const m of list) {
            if (m.name) base.set(m.name, m);
          }
        });
        for (const e of v.baseline.materials || []) {
          const m = base.get(e.name || '');
          if (!m) continue;
          if (e.color && m.color) m.color.set(e.color);
          if (typeof e.opacity === 'number') {
            m.opacity = e.opacity;
            m.transparent = e.opacity < 1;
          }
          if (typeof e.wireframe === 'boolean') m.wireframe = e.wireframe;
        }
      }
      for (const n of ov.nodes || []) {
        const o = (n.path != null && byPath.get(String(n.path))) || (n.name && byName.get(n.name));
        if (!o) continue;
        if (Array.isArray(n.position)) o.position.fromArray(n.position);
        if (Array.isArray(n.rotation)) o.quaternion.fromArray(n.rotation);
        if (Array.isArray(n.scale)) o.scale.fromArray(n.scale);
        if (typeof n.visible === 'boolean') o.visible = n.visible;
      }
      if (Array.isArray(ov.materials)) {
        const targets = new Map();
        v.model.traverse((o) => {
          const list = o.material ? (Array.isArray(o.material) ? o.material : [o.material]) : [];
          for (const m of list) {
            if (!m.name) continue;
            if (!targets.has(m.name)) targets.set(m.name, []);
            targets.get(m.name).push(m);
          }
        });
        for (const e of ov.materials) {
          for (const m of targets.get(e.name || '') || []) {
            if (e.color && m.color) m.color.set(e.color);
            if (typeof e.opacity === 'number') {
              m.opacity = e.opacity;
              m.transparent = e.opacity < 1;
            }
            if (typeof e.wireframe === 'boolean') m.wireframe = e.wireframe;
          }
        }
      }
      if (ov.camera) {
        if (Array.isArray(ov.camera.position)) v.camera.position.fromArray(ov.camera.position);
        if (Array.isArray(ov.camera.target)) v.controls.target.fromArray(ov.camera.target);
        v.controls.update();
      }
      if (typeof ov.background === 'string') v.scene.background.set(ov.background);
      return 'ok';
    }
  };
})();
