(() => {
  'use strict';
  const $ = (s) => document.querySelector(s);
  const audio = $('#audio-element');
  const video = $('#video-element');
  const overlay = $('#video-overlay');
  const toggle = $('#play-toggle');
  const seek = $('#seek');
  const speed = $('#playback-speed');
  let queue = [];
  let index = -1;
  let active = audio;
  let lastSave = 0;

  const formatTime = (s) => {
    if (!Number.isFinite(s) || s < 0) return '0:00';
    s = Math.floor(s);
    return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;
  };
  const getRowData = (element) => element ? {
    id: element.dataset.id,
    title: element.dataset.title,
    artist: element.dataset.artist,
    kind: element.dataset.kind,
    stream: element.dataset.stream,
    download: element.dataset.download
  } : null;
  const setQueue = (container, selected) => {
    if (!container) return;
    queue = Array.from(container.querySelectorAll('.track-row')).map(getRowData).filter(Boolean);
    index = Math.max(0, queue.findIndex((t) => t.id === selected));
    playTrack(index);
  };

  const updateToggle = () => { toggle.textContent = active.paused ? '▶' : '⏸'; };
  const storePosition = () => {
    if (index < 0 || !queue[index] || !Number.isFinite(active.currentTime)) return;
    const now = Date.now();
    if (now - lastSave < 4000) return;
    lastSave = now;
    try { localStorage.setItem('asd-progress-' + queue[index].id, String(Math.floor(active.currentTime))); } catch (_) { }
  };
  const playTrack = (nextIndex) => {
    if (nextIndex < 0 || nextIndex >= queue.length) return;
    audio.pause(); video.pause();
    index = nextIndex;
    const track = queue[index];
    active = track.kind === 'video' ? video : audio;
    $('#now-title').textContent = track.title || 'بدون عنوان';
    $('#now-artist').textContent = track.artist || '';
    $('#player-download').href = track.download;
    $('#player').classList.add('active');
    if (active === video) {
      overlay.hidden = false;
      document.body.classList.add('video-open');
    } else {
      overlay.hidden = true;
      document.body.classList.remove('video-open');
    }
    active.src = track.stream;
    active.playbackRate = Number(speed.value || 1);
    seek.value = 0;
    $('#current-time').textContent = '0:00';
    $('#total-time').textContent = '0:00';
    const restoreId = track.id;
    active.addEventListener('loadedmetadata', function restore() {
      active.removeEventListener('loadedmetadata', restore);
      if (!queue[index] || queue[index].id !== restoreId) return;
      try {
        const saved = Number(localStorage.getItem('asd-progress-' + restoreId) || 0);
        if (saved > 0 && Number.isFinite(active.duration) && saved < active.duration - 3) active.currentTime = saved;
      } catch (_) { }
    });
    active.play().then(updateToggle).catch(() => updateToggle());
    updateToggle();
  };
  const playNext = (direction) => {
    if (!queue.length) return;
    playTrack((index + direction + queue.length) % queue.length);
  };
  const mediaUpdate = (element) => {
    if (element !== active) return;
    seek.value = Number.isFinite(element.duration) && element.duration > 0 ? String(Math.round(element.currentTime / element.duration * 1000)) : '0';
    $('#current-time').textContent = formatTime(element.currentTime);
    $('#total-time').textContent = formatTime(element.duration);
    storePosition();
  };
  for (const element of [audio, video]) {
    element.addEventListener('timeupdate', () => mediaUpdate(element));
    element.addEventListener('durationchange', () => mediaUpdate(element));
    element.addEventListener('play', updateToggle);
    element.addEventListener('pause', updateToggle);
    element.addEventListener('ended', () => {
      if (element !== active || index < 0) return;
      try { localStorage.removeItem('asd-progress-' + queue[index].id); } catch (_) { }
      playNext(1);
    });
  }
  toggle.addEventListener('click', () => {
    if (index < 0) return;
    if (active.paused) {
      if (active === video) { overlay.hidden = false; document.body.classList.add('video-open'); }
      active.play().catch(() => {});
    } else active.pause();
  });
  $('#prev-track').addEventListener('click', () => playNext(-1));
  $('#next-track').addEventListener('click', () => playNext(1));
  seek.max = '1000';
  seek.addEventListener('input', () => {
    if (index < 0 || !Number.isFinite(active.duration)) return;
    active.currentTime = Number(seek.value) / 1000 * active.duration;
  });
  speed.addEventListener('change', () => { audio.playbackRate = video.playbackRate = Number(speed.value); });
  $('#volume').addEventListener('input', (event) => { audio.volume = video.volume = Number(event.target.value); });
  $('#close-video').addEventListener('click', () => { overlay.hidden = true; document.body.classList.remove('video-open'); video.pause(); });
  overlay.addEventListener('click', (event) => { if (event.target === overlay) $('#close-video').click(); });
  $('#menu-toggle').addEventListener('click', () => $('#sidebar').classList.toggle('open'));

  document.addEventListener('click', (event) => {
    const selectAll = event.target.closest('.select-all-tracks');
    if (selectAll) {
      selectAll.closest('.selection-form')?.querySelectorAll('.track-checkbox').forEach(box => { box.checked = selectAll.checked; });
      return;
    }
    const trackButton = event.target.closest('.track-play');
    if (trackButton) {
      const row = trackButton.closest('.track-row');
      setQueue(row?.closest('[data-playlist]'), row?.dataset.id);
      return;
    }
    const all = event.target.closest('.play-all');
    if (all) {
      const playlist = document.getElementById(all.dataset.playTarget);
      const first = playlist?.querySelector('.track-row');
      if (first) setQueue(playlist, first.dataset.id);
      return;
    }
    const link = event.target.closest('a.site-link');
    if (!link || event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey || event.altKey || event.shiftKey) return;
    const url = new URL(link.href, location.href);
    if (url.origin !== location.origin || link.target || link.hasAttribute('download')) return;
    event.preventDefault();
    navigate(url.href, true);
  });
  document.addEventListener('submit', (event) => {
    if (event.target.matches('.selection-form')) {
      const count = event.target.querySelectorAll('.track-checkbox:checked').length;
      if (!count) { event.preventDefault(); alert('اختر ملفًا واحدًا على الأقل.'); }
      return;
    }
    if (!event.target.matches('.search-form')) return;
    event.preventDefault();
    const q = new FormData(event.target).get('q') || '';
    navigate('/search?q=' + encodeURIComponent(q.toString()), true);
  });

  let navigationId = 0;
  async function navigate(url, push) {
    const id = ++navigationId;
    try {
      const response = await fetch(url, { headers: { 'X-Requested-With': 'MediaLibraryNavigation' } });
      if (!response.ok || !response.headers.get('Content-Type')?.includes('text/html')) throw new Error('Navigation failed');
      const html = new DOMParser().parseFromString(await response.text(), 'text/html');
      const content = html.querySelector('#page-content');
      if (!content || id !== navigationId) return;
      $('#page-content').innerHTML = content.innerHTML;
      document.title = html.title;
      if (push) history.pushState({}, '', url);
      $('#sidebar').classList.remove('open');
      window.scrollTo({ top: 0, behavior: 'auto' });
    } catch (_) { location.assign(url); }
  }
  window.addEventListener('popstate', () => navigate(location.href, false));
})();
