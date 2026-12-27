const stage = document.getElementById('stage');
const v = document.getElementById('v');
const glCanvas = document.getElementById('glCanvas');
const web = document.getElementById('web');
const dmCanvas = document.getElementById('dmCanvas');
const dmCtx = dmCanvas.getContext('2d');
const loader = document.getElementById('loader');
const loaderMsg = document.getElementById('loader-msg');
const osd = document.getElementById('osd');
const speedHoldBadge = document.getElementById('speedHold');
const controls = document.getElementById('controls');
const progWrap = document.getElementById('progWrap');
const progBuf = document.getElementById('progBuf');
const progFill = document.getElementById('progFill');
const progKnob = document.getElementById('progKnob');
const progTip = document.getElementById('progTip');
const playBtn = document.getElementById('playBtn');
const playIcon = document.getElementById('playIcon');
const timeText = document.getElementById('timeText');
const qualityBtn = document.getElementById('qualityBtn');
const qualityMenu = document.getElementById('qualityMenu');
const upscaleBtn = document.getElementById('upscaleBtn');
const upscaleMenu = document.getElementById('upscaleMenu');
const speedBtn = document.getElementById('speedBtn');
const speedMenu = document.getElementById('speedMenu');
const aspectBtn = document.getElementById('aspectBtn');
const aspectMenu = document.getElementById('aspectMenu');
const dmBtn = document.getElementById('dmBtn');
const dmMenu = document.getElementById('dmMenu');
const dmToggleItem = document.getElementById('dmToggleItem');
const dmOpacity = document.getElementById('dmOpacity');
const dmFont = document.getElementById('dmFont');
const muteBtn = document.getElementById('muteBtn');
const volSlider = document.getElementById('volSlider');
const fsBtn = document.getElementById('fsBtn');

let hls = null, activeLoadId = 0, lastProgressSent = 0, mediaRecoveredOnce = false, isWebMode = false;
let currentLines = [], currentRawUrl = '', triedMediaProxy = false;
let upscaleMode = 'off', aspectMode = 'contain', userSpeed = 1.0;
let osdTimer = null, hideTimer = null, scrubbing = false;
let holdTimer = null, holdingRight = false;
let gl = null, glProg = null, glTex = null, glPosBuf = null, glUniforms = {}, glFailed = false, glLoopActive = false;

// ============ Canvas 固定轨道防重叠弹幕引擎 ============
let dmItems = [], dmCursor = 0, activeDm = [];
let dmOn = true, dmAlpha = 0.9, dmFontSize = 20, dmAreaPct = 52;
let scrollTrackFreeAt = [], topTrackFreeAt = [], bottomTrackFreeAt = [];
let dmRafId = 0, dmLastFrameMs = 0;

function send(obj) { if (window.chrome && window.chrome.webview) window.chrome.webview.postMessage(obj); }
function fmt(s) { s = Math.max(0, Math.floor(s || 0)); return String(Math.floor(s / 60)).padStart(2, '0') + ':' + String(s % 60).padStart(2, '0'); }
function showLoader(text) { loaderMsg.textContent = text || '正在连接播放线路…'; loader.style.display = 'flex'; }
function hideLoader() { loader.style.display = 'none'; }
function showOsd(text) {
  clearTimeout(osdTimer);
  osd.textContent = text;
  osd.classList.add('show');
  osdTimer = setTimeout(() => osd.classList.remove('show'), 1100);
}
function closeMenus() { [qualityMenu, upscaleMenu, speedMenu, aspectMenu, dmMenu].forEach(m => m.classList.remove('open')); }
function toggleMenu(menu) {
  const was = menu.classList.contains('open');
  closeMenus();
  if (!was) menu.classList.add('open');
}
function wakeControls() {
  controls.classList.remove('hidden');
  clearTimeout(hideTimer);
  if (!v.paused && !isWebMode) {
    hideTimer = setTimeout(() => {
      if (!document.querySelector('.menu.open') && !scrubbing) controls.classList.add('hidden');
    }, 2600);
  }
}

function resizeDmCanvas() {
  const dpr = Math.min(2, window.devicePixelRatio || 1);
  const w = Math.max(1, dmCanvas.clientWidth || stage.clientWidth || 1);
  const h = Math.max(1, dmCanvas.clientHeight || stage.clientHeight || 1);
  if (dmCanvas.width !== Math.round(w * dpr) || dmCanvas.height !== Math.round(h * dpr)) {
    dmCanvas.width = Math.round(w * dpr);
    dmCanvas.height = Math.round(h * dpr);
  }
  dmCtx.setTransform(dpr, 0, 0, dpr, 0, 0);
  return { w, h };
}

function getDmTrackCount(h) {
  const rowHeight = Math.max(24, dmFontSize + 8);
  const usable = Math.max(rowHeight, (h - 72) * (dmAreaPct / 100));
  return Math.max(1, Math.min(12, Math.floor(usable / rowHeight)));
}

function resetDmAt(timeSec) {
  activeDm = [];
  scrollTrackFreeAt = [];
  topTrackFreeAt = [];
  bottomTrackFreeAt = [];
  if (dmRafId) { cancelAnimationFrame(dmRafId); dmRafId = 0; }
  dmLastFrameMs = 0;
  // 二分查找首个 >= timeSec - 0.5 的弹幕索引
  let lo = 0, hi = dmItems.length;
  const target = Math.max(0, timeSec - 0.5);
  while (lo < hi) {
    const mid = (lo + hi) >> 1;
    if (dmItems[mid].t < target) lo = mid + 1;
    else hi = mid;
  }
  dmCursor = lo;
  const { w, h } = resizeDmCanvas();
  dmCtx.clearRect(0, 0, w, h);
}

function pickTrack(freeAtArr, trackCount, nowMs) {
  for (let i = 0; i < trackCount; i++) {
    if ((freeAtArr[i] || 0) <= nowMs) return i;
  }
  return -1;
}

function spawnDmItem(item, nowMs) {
  const { w, h } = resizeDmCanvas();
  const trackCount = getDmTrackCount(h);
  const rowHeight = Math.max(24, dmFontSize + 8);
  dmCtx.font = `700 ${dmFontSize}px "Microsoft YaHei UI",system-ui,sans-serif`;
  const textWidth = dmCtx.measureText(item.text).width;
  const mode = item.mode === 4 || item.mode === 5 ? item.mode : 1;

  if (mode === 5 || mode === 4) {
    const pool = mode === 5 ? topTrackFreeAt : bottomTrackFreeAt;
    const track = pickTrack(pool, Math.min(6, trackCount), nowMs);
    if (track < 0) return;
    const lifeMs = 4000;
    pool[track] = nowMs + lifeMs + 120;
    const y = mode === 5 ? 28 + track * rowHeight : Math.max(28, h - 82 - track * rowHeight);
    activeDm.push({ text: item.text, color: item.color || '#FFFFFF', mode, x: (w - textWidth) * 0.5, y, w: textWidth, birthMs: nowMs, lifeMs, speed: 0 });
  } else {
    const track = pickTrack(scrollTrackFreeAt, trackCount, nowMs);
    if (track < 0) return;
    const lifeMs = 7600;
    const distance = w + textWidth + 60;
    const speed = distance / lifeMs; // px/ms
    // 保证尾部进入画面后留出安全间隔才允许下一条同轨弹幕进入
    const safeGapMs = (textWidth + 48) / Math.max(0.05, speed);
    scrollTrackFreeAt[track] = nowMs + safeGapMs;
    const y = 28 + track * rowHeight;
    activeDm.push({ text: item.text, color: item.color || '#FFFFFF', mode: 1, x: w + 16, y, w: textWidth, birthMs: nowMs, lifeMs, speed });
  }
  ensureDmLoop();
}

function ensureDmLoop() {
  if (dmRafId || !dmOn || v.paused || isWebMode || activeDm.length === 0) return;
  dmLastFrameMs = performance.now();
  dmRafId = requestAnimationFrame(tickDm);
}

function tickDm(nowMs) {
  dmRafId = 0;
  if (!dmOn || isWebMode) return;
  const dt = dmLastFrameMs > 0 ? Math.min(64, Math.max(0, nowMs - dmLastFrameMs)) : 16;
  dmLastFrameMs = nowMs;

  const { w, h } = resizeDmCanvas();
  dmCtx.clearRect(0, 0, w, h);
  dmCtx.save();
  dmCtx.globalAlpha = dmAlpha;
  dmCtx.font = `700 ${dmFontSize}px "Microsoft YaHei UI",system-ui,sans-serif`;
  dmCtx.lineWidth = 3;
  dmCtx.strokeStyle = 'rgba(0,0,0,0.85)';
  dmCtx.lineJoin = 'round';
  dmCtx.textBaseline = 'top';

  const next = [];
  for (let i = 0; i < activeDm.length; i++) {
    const d = activeDm[i];
    const age = nowMs - d.birthMs;
    if (age >= d.lifeMs) continue;
    if (d.mode === 1 && !v.paused) {
      d.x -= d.speed * dt;
    }
    if (d.mode === 1 && d.x + d.w < -20) continue;
    dmCtx.strokeText(d.text, d.x, d.y);
    dmCtx.fillStyle = d.color;
    dmCtx.fillText(d.text, d.x, d.y);
    next.push(d);
  }
  dmCtx.restore();
  activeDm = next;
  if (!v.paused && activeDm.length > 0) {
    dmRafId = requestAnimationFrame(tickDm);
  }
}

function pumpDanmaku(currentTimeSec) {
  if (!dmOn || isWebMode || dmItems.length === 0) return;
  const nowMs = performance.now();
  while (dmCursor < dmItems.length && dmItems[dmCursor].t <= currentTimeSec + 0.25) {
    const item = dmItems[dmCursor++];
    if (currentTimeSec - item.t <= 1.2) {
      spawnDmItem(item, nowMs);
    }
  }
}

// ============ WebGL2 超分辨率着色器（AMD CAS + Anime4K 边缘线条增强） ============
const VS_SRC = `#version 300 es
in vec2 a_pos;
out vec2 v_uv;
void main() {
  v_uv = a_pos * 0.5 + 0.5;
  v_uv.y = 1.0 - v_uv.y;
  gl_Position = vec4(a_pos, 0.0, 1.0);
}`;

const FS_SRC = `#version 300 es
precision highp float;
in vec2 v_uv;
out vec4 fragColor;
uniform sampler2D u_tex;
uniform vec2 u_texSize;
uniform int u_mode;

float luma(vec3 c) { return dot(c, vec3(0.299, 0.587, 0.114)); }

vec3 sampleCAS(vec2 uv, vec2 px, float sharpness) {
  vec3 a = texture(u_tex, uv + vec2(-px.x, -px.y)).rgb;
  vec3 b = texture(u_tex, uv + vec2(0.0, -px.y)).rgb;
  vec3 c = texture(u_tex, uv + vec2(px.x, -px.y)).rgb;
  vec3 d = texture(u_tex, uv + vec2(-px.x, 0.0)).rgb;
  vec3 e = texture(u_tex, uv).rgb;
  vec3 f = texture(u_tex, uv + vec2(px.x, 0.0)).rgb;
  vec3 g = texture(u_tex, uv + vec2(-px.x, px.y)).rgb;
  vec3 h = texture(u_tex, uv + vec2(0.0, px.y)).rgb;
  vec3 i = texture(u_tex, uv + vec2(px.x, px.y)).rgb;

  vec3 mn = min(min(min(d, e), min(f, b)), h);
  mn += min(mn, min(min(a, c), min(g, i)));
  vec3 mx = max(max(max(d, e), max(f, b)), h);
  mx += max(mx, max(max(a, c), max(g, i)));

  vec3 rcpM = 1.0 / max(mx, vec3(1e-5));
  vec3 amp = sqrt(clamp(min(mn, 2.0 - mx) * rcpM, 0.0, 1.0));
  float peak = -1.0 / mix(8.0, 5.0, sharpness);
  vec3 w = amp * peak;
  return clamp((b * w + d * w + f * w + h * w + e) / (1.0 + 4.0 * w), 0.0, 1.0);
}

void main() {
  vec2 px = 1.0 / max(u_texSize, vec2(1.0));
  if (u_mode == 1) {
    fragColor = vec4(sampleCAS(v_uv, px, 0.65), 1.0);
    return;
  }
  float sharp = (u_mode == 3) ? 0.92 : 0.72;
  vec3 base = sampleCAS(v_uv, px, sharp);

  float tl = luma(texture(u_tex, v_uv + vec2(-px.x, -px.y)).rgb);
  float tc = luma(texture(u_tex, v_uv + vec2(0.0, -px.y)).rgb);
  float tr = luma(texture(u_tex, v_uv + vec2(px.x, -px.y)).rgb);
  float ml = luma(texture(u_tex, v_uv + vec2(-px.x, 0.0)).rgb);
  float mr = luma(texture(u_tex, v_uv + vec2(px.x, 0.0)).rgb);
  float bl = luma(texture(u_tex, v_uv + vec2(-px.x, px.y)).rgb);
  float bc = luma(texture(u_tex, v_uv + vec2(0.0, px.y)).rgb);
  float br = luma(texture(u_tex, v_uv + vec2(px.x, px.y)).rgb);

  float gx = -tl - 2.0 * ml - bl + tr + 2.0 * mr + br;
  float gy = -tl - 2.0 * tc - tr + bl + 2.0 * bc + br;
  float edge = clamp(length(vec2(gx, gy)), 0.0, 1.0);
  float darken = (u_mode == 3) ? 0.16 : 0.09;
  vec3 lineRefined = base - vec3(edge * darken * (1.0 - luma(base)));
  if (u_mode == 3) {
    lineRefined = mix(vec3(luma(lineRefined)), lineRefined, 1.07);
  }
  fragColor = vec4(clamp(lineRefined, 0.0, 1.0), 1.0);
}`;

function initWebGL() {
  if (gl || glFailed) return !!gl;
  try {
    gl = glCanvas.getContext('webgl2', { antialias: false, alpha: false, preserveDrawingBuffer: false });
    if (!gl) { glFailed = true; return false; }
    const compile = (type, src) => {
      const sh = gl.createShader(type);
      gl.shaderSource(sh, src);
      gl.compileShader(sh);
      if (!gl.getShaderParameter(sh, gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(sh) || 'shader error');
      return sh;
    };
    glProg = gl.createProgram();
    gl.attachShader(glProg, compile(gl.VERTEX_SHADER, VS_SRC));
    gl.attachShader(glProg, compile(gl.FRAGMENT_SHADER, FS_SRC));
    gl.linkProgram(glProg);
    if (!gl.getProgramParameter(glProg, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(glProg) || 'link error');

    glPosBuf = gl.createBuffer();
    gl.bindBuffer(gl.ARRAY_BUFFER, glPosBuf);
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 1, -1, -1, 1, 1, 1]), gl.STATIC_DRAW);
    const loc = gl.getAttribLocation(glProg, 'a_pos');
    gl.enableVertexAttribArray(loc);
    gl.vertexAttribPointer(loc, 2, gl.FLOAT, false, 0, 0);

    glTex = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, glTex);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);

    glUniforms.tex = gl.getUniformLocation(glProg, 'u_tex');
    glUniforms.texSize = gl.getUniformLocation(glProg, 'u_texSize');
    glUniforms.mode = gl.getUniformLocation(glProg, 'u_mode');
    return true;
  } catch (err) {
    gl = null;
    glFailed = true;
    showOsd('当前显卡不支持 WebGL2 超分，已回退原画');
    return false;
  }
}

function renderWebGLFrame() {
  if (upscaleMode === 'off' || isWebMode || !gl || v.readyState < 2 || v.videoWidth <= 0) return false;
  const dpr = window.devicePixelRatio || 1;
  const maxStageW = Math.max(v.videoWidth, Math.round((stage.clientWidth || v.videoWidth) * dpr));
  const targetScale = upscaleMode === 'anime_ultra' ? 2.0 : 1.0;
  const cw = Math.max(1, Math.min(3840, maxStageW, Math.round(v.videoWidth * targetScale)));
  const ch = Math.max(1, Math.round(cw * (v.videoHeight / v.videoWidth)));
  if (glCanvas.width !== cw || glCanvas.height !== ch) {
    glCanvas.width = cw;
    glCanvas.height = ch;
  }
  try {
    gl.viewport(0, 0, cw, ch);
    gl.useProgram(glProg);
    gl.activeTexture(gl.TEXTURE0);
    gl.bindTexture(gl.TEXTURE_2D, glTex);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, v);
    gl.uniform1i(glUniforms.tex, 0);
    gl.uniform2f(glUniforms.texSize, v.videoWidth, v.videoHeight);
    gl.uniform1i(glUniforms.mode, upscaleMode === 'cas' ? 1 : upscaleMode === 'anime_balanced' ? 2 : 3);
    gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
    return true;
  } catch (err) {
    if (!triedMediaProxy && currentRawUrl && !currentRawUrl.includes('.m3u8')) {
      triedMediaProxy = true;
      const t = v.currentTime || 0;
      v.src = `https://player.local/media-proxy?url=${encodeURIComponent(currentRawUrl)}`;
      v.addEventListener('loadedmetadata', () => { if (t > 0.5) v.currentTime = t; safePlay(); }, { once: true });
      showOsd('已切换同源代理以启用超分与截图');
      return false;
    }
    setUpscaleMode('off', false);
    showOsd('视频源限制跨域着色，已自动恢复原画');
    return false;
  }
}

function scheduleVideoLoop() {
  if (glLoopActive || upscaleMode === 'off' || isWebMode) return;
  glLoopActive = true;
  const tick = () => {
    if (upscaleMode === 'off' || isWebMode) { glLoopActive = false; return; }
    renderWebGLFrame();
    if (v.requestVideoFrameCallback) {
      v.requestVideoFrameCallback(tick);
    } else if (!v.paused) {
      requestAnimationFrame(tick);
    } else {
      glLoopActive = false;
    }
  };
  if (v.requestVideoFrameCallback) v.requestVideoFrameCallback(tick);
  else requestAnimationFrame(tick);
}

function applyAspectMode(mode, notify) {
  aspectMode = mode || 'contain';
  const fit = aspectMode === 'cover' ? 'cover' : (aspectMode === '16:9' || aspectMode === '4:3') ? 'fill' : 'contain';
  v.style.objectFit = fit;
  glCanvas.style.objectFit = fit;
  if (aspectMode === '16:9' || aspectMode === '4:3') {
    const ratio = aspectMode === '16:9' ? '16 / 9' : '4 / 3';
    v.style.aspectRatio = ratio; glCanvas.style.aspectRatio = ratio;
    v.style.margin = 'auto'; glCanvas.style.margin = 'auto';
    v.style.maxHeight = '100%'; v.style.maxWidth = '100%';
    glCanvas.style.maxHeight = '100%'; glCanvas.style.maxWidth = '100%';
  } else {
    v.style.aspectRatio = ''; glCanvas.style.aspectRatio = '';
  }
  const map = { contain: '比例', cover: '铺满', '16:9': '16:9', '4:3': '4:3' };
  aspectBtn.textContent = map[aspectMode] || '比例';
  aspectMenu.querySelectorAll('.m-item').forEach(b => b.classList.toggle('active', b.dataset.asp === aspectMode));
  if (notify) { send({ evt: 'aspectChanged', mode: aspectMode }); showOsd(`画面比例：${aspectMode === 'contain' ? '自适应' : aspectMode === 'cover' ? '铺满无黑边' : aspectMode}`); }
}

function setUpscaleMode(mode, notify) {
  if (mode !== 'off' && !initWebGL()) mode = 'off';
  upscaleMode = mode || 'off';
  const labels = { off: '超分', cas: 'CAS', anime_balanced: '均衡', anime_ultra: '极致' };
  upscaleBtn.textContent = labels[upscaleMode] || '超分';
  upscaleBtn.classList.toggle('active', upscaleMode !== 'off');
  upscaleMenu.querySelectorAll('.m-item').forEach(b => b.classList.toggle('active', b.dataset.up === upscaleMode));
  if (upscaleMode === 'off' || isWebMode) {
    glCanvas.style.display = 'none';
    v.style.opacity = '1';
  } else {
    glCanvas.style.display = 'block';
    v.style.opacity = '0';
    renderWebGLFrame();
    scheduleVideoLoop();
  }
  if (notify) {
    send({ evt: 'upscaleChanged', mode: upscaleMode });
    const fullLabels = { off: '关闭（原画）', cas: '锐化 AMD CAS', anime_balanced: '动漫超分·均衡', anime_ultra: '动漫超分·极致' };
    showOsd(`超分：${fullLabels[upscaleMode]}`);
  }
}

function captureSnapshot() {
  if (isWebMode || v.readyState < 2 || v.videoWidth <= 0) {
    send({ evt: 'snapshotFailed', reason: '当前没有可截取的视频画面' });
    return;
  }
  try {
    let dataUrl = '', w = v.videoWidth, h = v.videoHeight;
    if (upscaleMode !== 'off' && gl && renderWebGLFrame()) {
      w = glCanvas.width; h = glCanvas.height;
      dataUrl = glCanvas.toDataURL('image/png');
    } else {
      const c = document.createElement('canvas');
      c.width = w; c.height = h;
      c.getContext('2d').drawImage(v, 0, 0, w, h);
      dataUrl = c.toDataURL('image/png');
    }
    send({ evt: 'snapshot', dataUrl, width: w, height: h, time: v.currentTime || 0, upscale: upscaleMode });
  } catch (err) {
    send({ evt: 'snapshotFailed', reason: String(err && err.message || err) });
  }
}

function makeTitleEl(text, marginTop) {
  const el = document.createElement('div');
  el.className = 'm-title';
  el.textContent = text;
  if (marginTop) el.style.marginTop = marginTop;
  return el;
}

function makeMenuBtn(primaryText, secondaryText, active, onClick) {
  const btn = document.createElement('button');
  btn.className = active ? 'm-item active' : 'm-item';
  const main = document.createElement('span');
  main.textContent = primaryText;
  btn.appendChild(main);
  if (secondaryText) {
    const sub = document.createElement('span');
    sub.style.opacity = '0.7';
    sub.textContent = secondaryText;
    btn.appendChild(sub);
  }
  btn.addEventListener('click', onClick);
  return btn;
}

// 严格使用 createElement + textContent 渲染远端规则源元数据，杜绝 DOM XSS。
function renderQualityMenu() {
  const nodes = [];
  if (hls && hls.levels && hls.levels.length > 0) {
    nodes.push(makeTitleEl('视频分辨率'));
    const cur = hls.currentLevel;
    nodes.push(makeMenuBtn('自动选择', '', hls.autoLevelEnabled, () => {
      if (hls) hls.currentLevel = -1;
      renderQualityMenu();
      closeMenus();
      showOsd('清晰度：自动');
    }));
    hls.levels.forEach((lv, i) => {
      const name = lv.height ? `${lv.height}P` : `轨道 ${i + 1}`;
      const br = lv.bitrate ? `${(lv.bitrate / 1e6).toFixed(1)}Mbps` : '';
      nodes.push(makeMenuBtn(name, br, !hls.autoLevelEnabled && cur === i, () => {
        if (hls) hls.currentLevel = i;
        renderQualityMenu();
        closeMenus();
        showOsd(`清晰度：${name}`);
      }));
    });
  } else if (v.videoHeight > 0) {
    nodes.push(makeTitleEl('当前分辨率'));
    const row = document.createElement('div');
    row.className = 'm-row';
    const label = document.createElement('span');
    label.textContent = `${v.videoWidth}×${v.videoHeight} 原画`;
    row.appendChild(label);
    nodes.push(row);
  }

  if (currentLines.length > 0) {
    nodes.push(makeTitleEl('快捷切换线路', '4px'));
    currentLines.forEach(l => {
      const idx = l.index;
      nodes.push(makeMenuBtn(String(l.label || ''), String(l.latency || ''), !!l.active, () => {
        send({ evt: 'switchLine', index: idx });
        closeMenus();
      }));
    });
  }

  if (nodes.length === 0) {
    const empty = document.createElement('div');
    empty.className = 'm-row';
    empty.textContent = '暂无可选分辨率';
    nodes.push(empty);
  }
  qualityMenu.replaceChildren(...nodes);
  if (v.videoHeight > 0) qualityBtn.textContent = v.videoHeight >= 1000 ? '1080P' : `${v.videoHeight}P`;
}

function updatePlayIcon() {
  const path = playIcon.querySelector('path');
  if (path) {
    path.setAttribute('d', v.paused ? 'M8 5v14l11-7z' : 'M6 19h4V5H6v14zm8-14v14h4V5h-4z');
  }
}

function updateProgressUI() {
  const dur = isFinite(v.duration) && v.duration > 0 ? v.duration : 0;
  const cur = v.currentTime || 0;
  const pct = dur > 0 ? Math.min(100, (cur / dur) * 100) : 0;
  progFill.style.width = pct + '%';
  progKnob.style.left = pct + '%';
  timeText.textContent = `${fmt(cur)} / ${fmt(dur)}`;
  if (v.buffered && v.buffered.length > 0 && dur > 0) {
    const end = v.buffered.end(v.buffered.length - 1);
    progBuf.style.width = Math.min(100, (end / dur) * 100) + '%';
  }
}

function seekBy(sec) {
  if (isWebMode) return;
  const dur = isFinite(v.duration) ? v.duration : 99999;
  v.currentTime = Math.max(0, Math.min(dur, (v.currentTime || 0) + sec));
  updateProgressUI();
  showOsd(sec > 0 ? `快进 +${sec}s` : `快退 ${sec}s`);
  wakeControls();
}

function setSpeed(sp, notify) {
  userSpeed = sp || 1.0;
  v.playbackRate = userSpeed;
  speedBtn.textContent = userSpeed === 1 ? '倍速' : `${userSpeed}x`;
  speedMenu.querySelectorAll('.m-item').forEach(b => b.classList.toggle('active', parseFloat(b.dataset.sp) === userSpeed));
  if (notify) { send({ evt: 'speedChanged', value: userSpeed }); showOsd(`倍速：${userSpeed}x`); }
}

function updateVolTrack() {
  const pct = Math.max(0, Math.min(100, parseInt(volSlider.value, 10) || 0));
  volSlider.style.background = `linear-gradient(90deg, #FB7299 ${pct}%, rgba(255,255,255,0.28) ${pct}%)`;
}

function safePlay() {
  const p = v.play();
  if (p && p.catch) {
    p.catch(() => {
      v.muted = true;
      volSlider.value = '0';
      updateVolTrack();
      v.play().catch(() => {});
    });
  }
}

function loadStream(msg) {
  activeLoadId = msg.loadId || 0;
  mediaRecoveredOnce = false;
  lastProgressSent = 0;
  triedMediaProxy = false;
  currentRawUrl = msg.url || '';
  resetDmAt(msg.resumeAt || 0);
  if (hls) { hls.destroy(); hls = null; }
  web.onload = null;

  if (msg.isWebPage) {
    isWebMode = true;
    glCanvas.style.display = 'none';
    controls.style.display = 'none';
    closeMenus();
    showLoader('正在载入源站网页播放器…');
    v.pause(); v.removeAttribute('src'); v.load(); v.style.display = 'none';
    web.style.display = 'block';
    const thisLoadId = activeLoadId;
    web.onload = () => {
      if (thisLoadId !== activeLoadId) return;
      hideLoader();
      send({ evt: 'playing', loadId: thisLoadId, isWebPage: true });
    };
    web.src = msg.url;
    return;
  }

  isWebMode = false;
  controls.style.display = '';
  web.style.display = 'none'; web.src = 'about:blank';
  v.style.display = 'block';
  v.muted = false;
  v.pause(); v.removeAttribute('src'); v.load();
  showLoader('正在缓冲视频首帧…');
  send({ evt: 'loading', loadId: activeLoadId, detail: '正在连接视频流…' });
  if (msg.upscale) setUpscaleMode(msg.upscale, false);
  if (msg.aspect) applyAspectMode(msg.aspect, false);

  const thisLoadId = activeLoadId;
  const resumeAt = msg.resumeAt || 0;
  const start = () => {
    if (thisLoadId !== activeLoadId) return;
    if (resumeAt > 0.5) { try { v.currentTime = resumeAt; } catch (e) {} }
    setSpeed(msg.speed || 1.0, false);
    safePlay();
    renderQualityMenu();
  };

  const lower = (msg.url || '').toLowerCase();
  if (lower.includes('.m3u8') && window.Hls && Hls.isSupported()) {
    const isLocal = lower.startsWith('http://127.0.0.1') || lower.startsWith('https://player.local');
    const hlsUrl = isLocal ? msg.url : (`https://player.local/hls-proxy?url=${encodeURIComponent(msg.url)}`);
    hls = new Hls({
      enableWorker: true,
      lowLatencyMode: false,
      manifestLoadingTimeOut: 12000,
      manifestLoadingMaxRetry: 1,
      levelLoadingTimeOut: 12000,
      levelLoadingMaxRetry: 1,
      fragLoadingTimeOut: 14000,
      fragLoadingMaxRetry: 2,
    });
    hls.on(Hls.Events.MANIFEST_PARSED, start);
    hls.on(Hls.Events.LEVEL_SWITCHED, () => renderQualityMenu());
    hls.on(Hls.Events.ERROR, (_, d) => {
      if (thisLoadId !== activeLoadId || !d.fatal) return;
      if (d.type === Hls.ErrorTypes.MEDIA_ERROR && !mediaRecoveredOnce) {
        mediaRecoveredOnce = true;
        hls.recoverMediaError();
        return;
      }
      const status = d.response && d.response.code ? ` (HTTP ${d.response.code})` : '';
      send({ evt: 'error', loadId: thisLoadId, reason: `${d.type}:${d.details}${status}` });
    });
    hls.loadSource(hlsUrl);
    hls.attachMedia(v);
  } else {
    v.src = msg.url;
    v.addEventListener('loadedmetadata', start, { once: true });
  }
}

function stopMedia() {
  activeLoadId++;
  if (hls) { hls.destroy(); hls = null; }
  web.onload = null;
  web.src = 'about:blank';
  web.style.display = 'none';
  glCanvas.style.display = 'none';
  v.pause();
  v.removeAttribute('src');
  v.load();
  resetDmAt(0);
  hideLoader();
}

v.addEventListener('playing', () => {
  if (isWebMode) return;
  hideLoader();
  updatePlayIcon();
  renderQualityMenu();
  scheduleVideoLoop();
  ensureDmLoop();
  send({ evt: 'playing', loadId: activeLoadId, duration: isFinite(v.duration) ? v.duration : 0, width: v.videoWidth || 0, height: v.videoHeight || 0 });
  wakeControls();
});
v.addEventListener('pause', () => { updatePlayIcon(); wakeControls(); });
v.addEventListener('seeked', () => { if (!isWebMode) resetDmAt(v.currentTime || 0); });
v.addEventListener('canplay', () => {
  if (isWebMode || v.readyState < 2) return;
  hideLoader();
  send({ evt: 'meta', width: v.videoWidth || 0, height: v.videoHeight || 0 });
  send({ evt: 'playing', loadId: activeLoadId, duration: isFinite(v.duration) ? v.duration : 0, width: v.videoWidth || 0, height: v.videoHeight || 0 });
});
v.addEventListener('waiting', () => { if (!isWebMode) showLoader('正在缓冲…'); });
v.addEventListener('timeupdate', () => {
  if (isWebMode) return;
  updateProgressUI();
  const nowMs = Date.now();
  if (nowMs - lastProgressSent >= 900) {
    lastProgressSent = nowMs;
    send({ evt: 'progress', loadId: activeLoadId, time: v.currentTime || 0, duration: isFinite(v.duration) ? v.duration : 0, playing: !v.paused });
  }
  pumpDanmaku(v.currentTime || 0);
});
v.addEventListener('ended', () => { if (!isWebMode) send({ evt: 'ended', loadId: activeLoadId }); });
v.addEventListener('error', () => {
  if (isWebMode) return;
  if (!triedMediaProxy && currentRawUrl && !currentRawUrl.includes('.m3u8')) {
    triedMediaProxy = true;
    v.src = `https://player.local/media-proxy?url=${encodeURIComponent(currentRawUrl)}`;
    v.addEventListener('loadedmetadata', () => safePlay(), { once: true });
    return;
  }
  const code = v.error ? v.error.code : 0;
  send({ evt: 'error', loadId: activeLoadId, reason: `VIDEO_ERR_${code}` });
});

stage.addEventListener('mousemove', wakeControls);
stage.addEventListener('click', e => {
  if (e.target === v || e.target === glCanvas || e.target === stage) {
    closeMenus();
    if (!isWebMode) { if (v.paused) safePlay(); else v.pause(); }
  }
});
stage.addEventListener('dblclick', e => {
  if (e.target === v || e.target === glCanvas || e.target === stage) send({ evt: 'toggleFullscreen' });
});
window.addEventListener('resize', resizeDmCanvas);

playBtn.onclick = () => { if (v.paused) safePlay(); else v.pause(); };
document.getElementById('rewBtn').onclick = () => seekBy(-10);
document.getElementById('fwdBtn').onclick = () => seekBy(10);
document.getElementById('nextBtn').onclick = () => send({ evt: 'nextEpisode' });
qualityBtn.onclick = () => { renderQualityMenu(); toggleMenu(qualityMenu); };
upscaleBtn.onclick = () => toggleMenu(upscaleMenu);
speedBtn.onclick = () => toggleMenu(speedMenu);
aspectBtn.onclick = () => toggleMenu(aspectMenu);
dmBtn.onclick = () => toggleMenu(dmMenu);
document.getElementById('shotBtn').onclick = captureSnapshot;
fsBtn.onclick = () => send({ evt: 'toggleFullscreen' });

upscaleMenu.querySelectorAll('[data-up]').forEach(b => b.onclick = () => { setUpscaleMode(b.dataset.up, true); closeMenus(); });
speedMenu.querySelectorAll('[data-sp]').forEach(b => b.onclick = () => { setSpeed(parseFloat(b.dataset.sp), true); closeMenus(); });
aspectMenu.querySelectorAll('[data-asp]').forEach(b => b.onclick = () => { applyAspectMode(b.dataset.asp, true); closeMenus(); });
dmToggleItem.onclick = () => {
  dmOn = !dmOn;
  dmBtn.classList.toggle('active', dmOn);
  dmToggleItem.textContent = `弹幕显示：${dmOn ? '开' : '关'}`;
  if (!dmOn) resetDmAt(v.currentTime || 0);
  send({ evt: 'danmakuChanged', enabled: dmOn });
};
dmOpacity.oninput = () => { dmAlpha = parseInt(dmOpacity.value, 10) / 100; };
dmFont.oninput = () => { dmFontSize = parseInt(dmFont.value, 10); };
dmMenu.querySelectorAll('[data-area]').forEach(b => b.onclick = () => {
  dmAreaPct = parseInt(b.dataset.area, 10);
  dmMenu.querySelectorAll('[data-area]').forEach(x => x.classList.toggle('active', x === b));
});

muteBtn.onclick = () => { v.muted = !v.muted; volSlider.value = v.muted ? '0' : String(Math.round(v.volume * 100)); updateVolTrack(); showOsd(v.muted ? '已静音' : `音量 ${Math.round(v.volume * 100)}%`); };
volSlider.oninput = () => { v.volume = parseInt(volSlider.value, 10) / 100; v.muted = v.volume === 0; updateVolTrack(); };

function scrubTo(clientX) {
  const rect = progWrap.getBoundingClientRect();
  const ratio = Math.max(0, Math.min(1, (clientX - rect.left) / Math.max(1, rect.width)));
  if (isFinite(v.duration) && v.duration > 0) {
    v.currentTime = ratio * v.duration;
    updateProgressUI();
  }
}
progWrap.addEventListener('mousedown', e => { scrubbing = true; scrubTo(e.clientX); });
window.addEventListener('mousemove', e => {
  if (scrubbing) scrubTo(e.clientX);
  if (e.target === progWrap || progWrap.contains(e.target)) {
    const rect = progWrap.getBoundingClientRect();
    const ratio = Math.max(0, Math.min(1, (e.clientX - rect.left) / Math.max(1, rect.width)));
    progTip.style.left = (ratio * 100) + '%';
    progTip.textContent = fmt((v.duration || 0) * ratio);
    progTip.style.display = 'block';
  } else {
    progTip.style.display = 'none';
  }
});
window.addEventListener('mouseup', () => { scrubbing = false; });

window.addEventListener('keydown', e => {
  if (e.code === 'Space') { e.preventDefault(); if (v.paused) safePlay(); else v.pause(); }
  else if (e.code === 'ArrowLeft') { e.preventDefault(); seekBy(e.shiftKey ? -15 : -5); }
  else if (e.code === 'ArrowRight') {
    e.preventDefault();
    if (e.repeat) return;
    if (e.shiftKey) { seekBy(15); return; }
    holdingRight = false;
    clearTimeout(holdTimer);
    holdTimer = setTimeout(() => {
      holdingRight = true;
      v.playbackRate = 2.0;
      speedHoldBadge.style.display = 'block';
    }, 320);
  }
  else if (e.code === 'ArrowUp') { e.preventDefault(); v.muted = false; v.volume = Math.min(1, v.volume + 0.1); volSlider.value = String(Math.round(v.volume * 100)); updateVolTrack(); showOsd(`音量 ${Math.round(v.volume * 100)}%`); }
  else if (e.code === 'ArrowDown') { e.preventDefault(); v.volume = Math.max(0, v.volume - 0.1); volSlider.value = String(Math.round(v.volume * 100)); updateVolTrack(); showOsd(`音量 ${Math.round(v.volume * 100)}%`); }
  else if (e.key === 's' || e.key === 'S') { captureSnapshot(); }
  else if (e.key === 'f' || e.key === 'F') { send({ evt: 'toggleFullscreen' }); }
  else if (e.key === 'd' || e.key === 'D') { dmToggleItem.click(); }
  else if (e.key === 'n' || e.key === 'N') { send({ evt: 'nextEpisode' }); }
  else if (e.key === 'Escape') { send({ evt: 'exitFullscreen' }); }
});
window.addEventListener('keyup', e => {
  if (e.code === 'ArrowRight') {
    clearTimeout(holdTimer);
    if (holdingRight) {
      holdingRight = false;
      v.playbackRate = userSpeed;
      speedHoldBadge.style.display = 'none';
    } else if (!e.shiftKey) {
      seekBy(5);
    }
  }
});

if (window.chrome && window.chrome.webview) {
  window.chrome.webview.addEventListener('message', e => {
    const m = e.data;
    if (!m || !m.cmd) return;
    if (m.cmd === 'load') loadStream(m);
    else if (m.cmd === 'stop') stopMedia();
    else if (m.cmd === 'toggle') { if (v.paused) safePlay(); else v.pause(); }
    else if (m.cmd === 'pause') { v.pause(); }
    else if (m.cmd === 'skip') { seekBy(m.sec || 85); }
    else if (m.cmd === 'seek') { seekBy(m.sec || 10); }
    else if (m.cmd === 'speed') { setSpeed(m.value || 1.0, false); }
    else if (m.cmd === 'upscale') { setUpscaleMode(m.mode || 'off', false); }
    else if (m.cmd === 'aspect') { applyAspectMode(m.mode || 'contain', false); }
    else if (m.cmd === 'snapshot') { captureSnapshot(); }
    else if (m.cmd === 'lines') { currentLines = m.items || []; renderQualityMenu(); }
    else if (m.cmd === 'toast') { showOsd(m.text || ''); }
    else if (m.cmd === 'danmaku') {
      dmItems = (m.items || []).slice().sort((a, b) => (a.t || 0) - (b.t || 0));
      resetDmAt(v.currentTime || 0);
    }
    else if (m.cmd === 'danmakuToggle') {
      dmOn = !!m.enabled;
      dmBtn.classList.toggle('active', dmOn);
      dmToggleItem.textContent = `弹幕显示：${dmOn ? '开' : '关'}`;
      if (!dmOn) resetDmAt(v.currentTime || 0);
    }
  });
}

setSpeed(1.0, false);
applyAspectMode('contain', false);
updateVolTrack();
resizeDmCanvas();
send({ evt: 'ready', hasHls: !!(window.Hls && Hls.isSupported()), secure: window.isSecureContext });
