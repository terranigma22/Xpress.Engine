// Todas las rutas, pintadas desde el contrato del motor (openapi.json). Al publicar la web se copia junto a ella;
// abierta desde el repositorio no está, y se pide a GitHub.
(function () {
  'use strict';

  const PUBLISHED = 'openapi.json';
  const IN_GITHUB = 'https://raw.githubusercontent.com/terranigma22/Xpress.Engine/main/src/Xpress.Engine.Server/openapi.json';
  const MODULES = { Copy: ['Copiar', 'Copy'], Index: ['Buscar', 'Search'], Convert: ['Convertir', 'Convert'] };

  const esc = s => String(s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
  const t = (es, en) => `<span lang="es">${es}</span><span lang="en">${en}</span>`;
  const nameOf = ref => ref.split('/').pop();

  const box = document.getElementById('routes');
  box.innerHTML = `<p>${t('Cargando el contrato…', 'Loading the contract…')}</p>`;
  load(PUBLISHED)
    .catch(() => load(IN_GITHUB))
    .then(draw)
    .catch(() => {
      box.innerHTML = `<div class="note warn"><p>${t(
        'No se pudo cargar el contrato. Sin internet no se ve aquí; está en el repositorio, en <code>src/Xpress.Engine.Server/openapi.json</code>.',
        'The contract could not be loaded. It is not shown here without internet; it is in the repository, at <code>src/Xpress.Engine.Server/openapi.json</code>.')}</p></div>`;
    });

  async function load(url) {
    const answer = await fetch(url);
    if (!answer.ok) throw new Error(answer.status);
    return answer.json();
  }

  function draw(contract) {
    const schemas = contract.components.schemas;
    const groups = new Map();
    for (const [path, methods] of Object.entries(contract.paths)) {
      for (const [method, route] of Object.entries(methods)) {
        const tag = route.tags[0];
        if (!groups.has(tag)) groups.set(tag, []);
        groups.get(tag).push({ path, method: method.toUpperCase(), route });
      }
    }

    // Los tipos que se nombran en las rutas, y los que nombran ellos: van al final, una vez cada uno.
    const used = new Set();
    let html = `<p><input type="search" id="find" placeholder="/targets, copy…" aria-label="Buscar una ruta / Find a route"></p>`;
    let module = '';
    const order = Object.keys(MODULES);
    const sorted = [...groups].sort(([a], [b]) => order.indexOf(a.split('/')[0]) - order.indexOf(b.split('/')[0]));
    for (const [tag, routes] of sorted) {
      const [mod, feature] = tag.split('/');
      if (mod !== module) {
        module = mod;
        html += `<h2>${t(...(MODULES[mod] || [mod, mod]))}</h2>`;
      }
      html += `<section><h3>${esc(feature)}</h3>${routes.map(routeOf).join('')}</section>`;
    }
    const types = [];
    for (const name of used) types.push(typeOf(name));   // un Set recorre también lo que se le añade mientras
    html += `<h2>${t('Tipos', 'Types')}</h2>${types.sort((a, b) => a.name.localeCompare(b.name)).map(x => x.html).join('')}`;
    box.innerHTML = html;

    box.querySelector('#find').addEventListener('input', e => {
      const words = e.target.value.toLowerCase().split(/\s+/).filter(Boolean);
      box.querySelectorAll('.route').forEach(r => { r.hidden = !words.every(w => r.dataset.find.includes(w)); });
      box.querySelectorAll('section').forEach(s => { s.hidden = !s.querySelector('.route:not([hidden])'); });
    });
    const open = () => {
      const target = location.hash.startsWith('#type-') && document.getElementById(location.hash.slice(1));
      if (target) { target.open = true; target.scrollIntoView(); }
    };
    addEventListener('hashchange', open);
    open();
    document.dispatchEvent(new Event('xpress-docs-changed'));

    function routeOf({ path, method, route }) {
      const parameters = (route.parameters || []).map(p => row(p.name, p.schema, p.required));
      const body = route.requestBody?.content?.['application/json']?.schema;
      const answer = Object.values(route.responses['200']?.content || {})[0]?.schema;
      const data = answer?.$ref && schemas[nameOf(answer.$ref)].properties?.data;
      const find = `${method} ${path} ${route.summary}`.toLowerCase();
      return `<details class="route" data-find="${esc(find).replace(/"/g, '&quot;')}">
        <summary><b class="verb ${method.toLowerCase()}">${method}</b> <code>${esc(path)}</code><span>${esc(route.summary)}</span></summary>
        ${parameters.length ? `<h4>${t('En la dirección', 'In the address')}</h4>${table(parameters)}` : ''}
        ${body ? `<h4>${t('Se manda', 'You send')}</h4>${fieldsOf(body)}` : ''}
        <h4>${t('Contesta en', 'Answers in')} <code>data</code></h4>${data ? fieldsOf(data) : `<p>${t('Nada: solo <code>ok</code>.', 'Nothing: just <code>ok</code>.')}</p>`}
      </details>`;
    }

    /** Los campos de un tipo; si es una lista o un dato suelto, su nombre. */
    function fieldsOf(schema) {
      const real = (schema.oneOf || [schema]).find(s => s.type !== 'null');
      const type = real.$ref && schemas[nameOf(real.$ref)];
      return type?.properties ? table(rowsOf(type)) : `<p>${typeName(real)}</p>`;
    }

    function rowsOf(type) {
      return Object.entries(type.properties).map(([name, schema]) => row(name, schema, (type.required || []).includes(name)));
    }

    function row(name, schema, required) {
      const fixed = schema.default !== undefined && schema.default !== null ? ` = ${esc(JSON.stringify(schema.default))}` : '';
      return `<tr><td><code>${esc(name)}</code></td><td>${typeName(schema)}${fixed}</td><td>${required ? '' : t('opcional', 'optional')}</td></tr>`;
    }

    function table(rows) { return `<table><tbody>${rows.join('')}</tbody></table>`; }

    function typeName(schema) {
      if (schema.$ref) {
        const name = nameOf(schema.$ref);
        used.add(name);
        return `<a href="#type-${name}">${name}</a>`;
      }
      if (schema.oneOf) return schema.oneOf.filter(s => s.type !== 'null').map(typeName).join(' | ');
      if (schema.enum) return schema.enum.map(v => `<code>${esc(v)}</code>`).join(' ');
      const type = [].concat(schema.type || 'any').filter(x => x !== 'null').join(' | ');
      if (type === 'array') return `${t('lista de', 'list of')} ${typeName(schema.items || {})}`;
      return esc(type);
    }

    function typeOf(name) {
      const type = schemas[name];
      const inside = type.properties ? table(rowsOf(type)) : `<p>${typeName({ ...type, enum: type.enum?.filter(v => v !== null) })}</p>`;
      return { name, html: `<details class="type" id="type-${name}"><summary><code>${name}</code></summary>${inside}</details>` };
    }
  }
})();
