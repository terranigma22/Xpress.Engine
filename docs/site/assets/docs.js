// Documentación de Xpress Engine: cabecera, navegación, índice, idioma (ES/EN), tema y copiar código.
// Sin dependencias. Sin JavaScript, cada página se lee igual en español.
(function () {
  'use strict';

  const PAGES = [
    { group: { es: 'Empezar', en: 'Start' }, items: [
      ['docs', 'Qué es Xpress Engine', 'What Xpress Engine is'],
      ['api', 'La primera copia', 'The first copy'],
      ['por-que', 'Por qué está hecho así', 'Why it is built this way'],
    ] },
    { group: { es: 'Los motores', en: 'The engines' }, items: [
      ['motor-copiar', 'Copiar', 'Copy'],
      ['motor-explorar', 'Explorar', 'Explore'],
      ['motor-buscar', 'Buscar', 'Search'],
      ['motor-convertir', 'Convertir', 'Convert'],
      ['motor-observar', 'Observar', 'Observe'],
      ['motor-dispositivos', 'Dispositivos', 'Devices'],
      ['motor-servidor', 'Servidor', 'Server'],
    ] },
    { group: { es: 'Consulta', en: 'Reference' }, items: [
      ['ajustes', 'Ajustes y valores de serie', 'Settings and defaults'],
      ['rutas', 'Todas las rutas', 'Every route'],
    ] },
    { group: { es: 'La app de ejemplo', en: 'The sample app' }, items: [
      ['app', 'Primeros pasos', 'Getting started'],
      ['app-destinos', 'Destinos', 'Targets'],
      ['app-tirar', 'Tirar: modos y estructura', 'Dropping: modes and structure'],
      ['app-explorador', 'Explorador y lista de trabajo', 'Explorer and work list'],
      ['app-lectores', 'Lectores', 'Readers'],
      ['app-sesiones', 'Desconexiones y sesiones', 'Disconnections and sessions'],
      ['app-red', 'Carpetas de red', 'Network folders'],
      ['app-hoy', 'Hoy, Registro y Dispositivos', 'Today, Log and Devices'],
      ['app-ajustes', 'Configuración', 'Settings'],
      ['faq', 'Preguntas frecuentes', 'FAQ'],
    ] },
  ];

  const root = document.documentElement;
  const store = { get: k => { try { return localStorage.getItem(k); } catch { return null; } },
                  set: (k, v) => { try { localStorage.setItem(k, v); } catch { /* sin almacenamiento: solo esta visita */ } } };

  // Idioma: ?lang= (lo pasa la app), lo elegido antes o el del navegador.
  const fromUrl = new URLSearchParams(location.search).get('lang');
  const lang = ['es', 'en'].includes(fromUrl) ? fromUrl
    : store.get('xpress-docs-lang') || ((navigator.language || 'es').startsWith('es') ? 'es' : 'en');
  setLang(lang, false);
  const theme = store.get('xpress-docs-theme');
  if (theme === 'light' || theme === 'dark') root.dataset.theme = theme;

  function setLang(l, save) {
    root.dataset.lang = l;
    root.lang = l;
    if (save) store.set('xpress-docs-lang', l);
    document.querySelectorAll('[data-title-' + l + ']').forEach(e => { document.title = e.getAttribute('data-title-' + l); });
  }

  const t = (es, en) => `<span lang="es">${es}</span><span lang="en">${en}</span>`;

  document.addEventListener('DOMContentLoaded', () => {
    const page = document.body.dataset.page || 'index';
    const main = document.querySelector('main');
    if (!main) return;
    // La portada del producto: sin menú lateral ni índice, con enlaces a la documentación.
    const landing = document.body.classList.contains('landing');

    // Cabecera.
    const top = document.createElement('header');
    top.className = 'top';
    top.innerHTML = `
      <button class="menu-toggle" type="button" aria-expanded="false">${t('Menú', 'Menu')}</button>
      <a class="brand" href="index.html" aria-label="Xpress Engine">
        <svg width="26" height="26" viewBox="0 0 26 26" aria-hidden="true">
          <rect x="1" y="9" width="7" height="8" rx="2" fill="var(--accent)"/>
          <path d="M8 13 L13 5 M8 13 L13 13 M8 13 L13 21" stroke="var(--line-2)" stroke-width="1.6" fill="none"/>
          <rect x="13" y="2.5" width="12" height="5" rx="2" fill="var(--lane)"/><rect x="13" y="2.5" width="10" height="5" rx="2" fill="var(--accent)"/>
          <rect x="13" y="10.5" width="12" height="5" rx="2" fill="var(--lane)"/><rect x="13" y="10.5" width="7" height="5" rx="2" fill="var(--accent)"/>
          <rect x="13" y="18.5" width="12" height="5" rx="2" fill="var(--lane)"/><rect x="13" y="18.5" width="4" height="5" rx="2" fill="var(--ok)"/>
        </svg>
        <span class="name">Xpress Engine</span>${landing ? '' : ` <small>${t('Documentación', 'Documentation')}</small>`}
      </a>
      <span class="spacer"></span>
      <nav class="toplinks" aria-label="Enlaces / Links">
        <a href="docs.html"${landing ? '' : ' aria-current="page"'}>${t('Documentación', 'Docs')}</a>
        <a href="https://github.com/terranigma22/Xpress.Engine">GitHub</a>
      </nav>
      <div class="seg" role="group" aria-label="Idioma / Language">
        <button type="button" data-set-lang="es">ES</button><button type="button" data-set-lang="en">EN</button>
      </div>
      <div class="seg" role="group" aria-label="Tema / Theme">
        <button type="button" data-set-theme="auto" title="Auto"><span class="full">Auto</span><span class="short" aria-hidden="true">A</span></button>
        <button type="button" data-set-theme="light" title="Claro / Light"><span class="full">${t('Claro', 'Light')}</span><span class="short" aria-hidden="true">☀</span></button>
        <button type="button" data-set-theme="dark" title="Oscuro / Dark"><span class="full">${t('Oscuro', 'Dark')}</span><span class="short" aria-hidden="true">☾</span></button>
      </div>`;

    // Navegación.
    const nav = document.createElement('nav');
    nav.className = 'nav';
    nav.setAttribute('aria-label', 'Secciones');
    const flat = [];
    nav.innerHTML = PAGES.map(g => `<h2>${t(g.group.es, g.group.en)}</h2><ul>` + g.items.map(([file, es, en]) => {
      flat.push([file, es, en]);
      return `<li><a href="${file}.html"${file === page ? ' aria-current="page"' : ''}>${t(es, en)}</a></li>`;
    }).join('') + '</ul>').join('');

    // Índice de la página: los h2 del idioma visible.
    const toc = document.createElement('aside');
    toc.className = 'toc';

    const layout = document.createElement('div');
    layout.className = landing ? 'layout solo' : 'layout';
    main.parentNode.insertBefore(layout, main);
    if (landing) layout.append(main); else layout.append(nav, main, toc);
    document.body.prepend(top);
    if (landing) top.querySelector('.menu-toggle').remove();

    // Anterior / siguiente.
    const at = flat.findIndex(p => p[0] === page);
    if (at >= 0 && !landing) {
      const prev = flat[at - 1], next = flat[at + 1];
      const pager = document.createElement('nav');
      pager.className = 'pager';
      pager.setAttribute('aria-label', 'Páginas');
      pager.innerHTML =
        (prev ? `<a href="${prev[0]}.html"><span>${t('Anterior', 'Previous')}</span>${t(prev[1], prev[2])}</a>` : '') +
        (next ? `<a class="next" href="${next[0]}.html"><span>${t('Siguiente', 'Next')}</span>${t(next[1], next[2])}</a>` : '');
      main.querySelector('article')?.append(pager);
    }

    function buildToc() {
      // Anclas para los títulos.
      main.querySelectorAll('h2, h3').forEach(h => {
        if (!h.id) h.id = (h.closest('[lang]')?.getAttribute('lang') || 'x') + '-' +
          h.textContent.toLowerCase().normalize('NFD').replace(/[̀-ͯ]/g, '').replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '');
      });
      const l = root.dataset.lang;
      const heads = [...main.querySelectorAll('article h2')].filter(h => (h.closest('[lang]')?.getAttribute('lang') || l) === l);
      toc.innerHTML = heads.length < 2 ? '' :
        `<p>${l === 'es' ? 'En esta página' : 'On this page'}</p><ul>` +
        heads.map(h => `<li><a href="#${h.id}">${(h.querySelector(`[lang="${l}"]`) || h).textContent}</a></li>`).join('') + '</ul>';
      spy(heads);
    }

    let observer;
    function spy(heads) {
      observer?.disconnect();
      if (!('IntersectionObserver' in window)) return;
      observer = new IntersectionObserver(entries => {
        entries.forEach(e => {
          if (!e.isIntersecting) return;
          toc.querySelectorAll('a').forEach(a => a.classList.toggle('on', a.getAttribute('href') === '#' + e.target.id));
        });
      }, { rootMargin: '-60px 0px -70% 0px' });
      heads.forEach(h => observer.observe(h));
    }

    function syncButtons() {
      top.querySelectorAll('[data-set-lang]').forEach(b => b.setAttribute('aria-pressed', String(b.dataset.setLang === root.dataset.lang)));
      const th = root.dataset.theme || 'auto';
      top.querySelectorAll('[data-set-theme]').forEach(b => b.setAttribute('aria-pressed', String(b.dataset.setTheme === th)));
    }

    top.addEventListener('click', e => {
      const b = e.target.closest('button');
      if (!b) return;
      if (b.dataset.setLang) { setLang(b.dataset.setLang, true); buildToc(); }
      if (b.dataset.setTheme) {
        if (b.dataset.setTheme === 'auto') delete root.dataset.theme; else root.dataset.theme = b.dataset.setTheme;
        store.set('xpress-docs-theme', b.dataset.setTheme);
      }
      if (b.classList.contains('menu-toggle')) {
        const open = document.body.classList.toggle('nav-open');
        b.setAttribute('aria-expanded', String(open));
      }
      syncButtons();
    });

    // Resaltado mínimo (comentarios y cadenas) y copiar.
    main.querySelectorAll('pre > code:not(.text)').forEach(code => {
      const esc = s => s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
      code.innerHTML = code.textContent.split(/("(?:[^"\\\n]|\\.)*"|(?<!:)\/\/[^\n]*)/).map((part, i) =>
        i % 2 ? `<span class="${part[0] === '"' ? 's' : 'c'}">${esc(part)}</span>` : esc(part)).join('');
    });
    main.querySelectorAll('pre').forEach(pre => {
      const b = document.createElement('button');
      b.type = 'button';
      b.className = 'copy';
      b.innerHTML = t('Copiar', 'Copy');
      b.addEventListener('click', async () => {
        try {
          await navigator.clipboard.writeText(pre.querySelector('code')?.textContent ?? pre.textContent);
          b.innerHTML = t('Copiado', 'Copied');
        } catch { b.innerHTML = t('No se pudo copiar', 'Could not copy'); }
        setTimeout(() => { b.innerHTML = t('Copiar', 'Copy'); }, 1600);
      });
      pre.append(b);
    });

    document.addEventListener('xpress-docs-changed', buildToc);   // una página que se pinta después (las rutas)
    setLang(root.dataset.lang, false);
    buildToc();
    syncButtons();
  });
})();
