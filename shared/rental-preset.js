(function (expectedPath, preset) {
  'use strict';

  const onRentalPage = () => window.top === window &&
    (location.origin === 'https://www.autodl.com' || location.origin === 'https://autodl.com') &&
    expectedPath.startsWith('/create/') && location.pathname.replace(/\/$/, '') === expectedPath;
  if (!onRentalPage() || !preset || !Array.isArray(preset.image) || preset.image.length !== 4 ||
    !preset.image.every(label => typeof label === 'string' && label.trim()) ||
    !Number.isSafeInteger(preset.expansionGb) || preset.expansionGb < 0) return { status: 'manual' };

  const previous = window.__autoDlRentalPreset;
  if (previous && previous.path === expectedPath) return previous;
  const state = { path: expectedPath, status: 'pending', expansionGb: 0 };
  window.__autoDlRentalPreset = state;
  const deadline = Date.now() + 15000;
  const pause = () => new Promise(resolve => setTimeout(resolve, 80));
  const normalize = text => text.toLowerCase().replace(/[\s()（）]/g, '');
  const image = preset.image.map(normalize);
  const size = preset.expansionGb;
  let input;

  function matches(text, level) {
    const target = image[level];
    if (text === target) return true;
    if (level === 0) return /^miniconda3?$/.test(text) && /^miniconda3?$/.test(target);
    if (level === 1) return /^(?:mini)?conda3$/.test(text) && /^(?:mini)?conda3$/.test(target);
    if (level === 2) {
      const system = text.replace(/^(?:python|py)/, '');
      // The original preset specifies Ubuntu only. Explicit Python choices must match exactly.
      return system === target.replace(/^(?:python|py)/, '') ||
        /^ubuntu\d+\.\d+$/.test(target) && /^3\.\d+(?:\.\d+)?ubuntu/.test(system) && system.endsWith(target);
    }
    const cuda = label => label.replace(/^cuda/, '').replace(/^(\d+\.\d+)\.0$/, '$1');
    return cuda(text) === cuda(target);
  }

  function stop(status) {
    if (state.status !== 'pending') return;
    state.status = status;
    document.removeEventListener('pointerdown', manual, true);
    document.removeEventListener('keydown', manual, true);
  }

  function manual() { stop('manual'); }
  document.addEventListener('pointerdown', manual, true);
  document.addEventListener('keydown', manual, true);

  async function waitFor(read) {
    while (state.status === 'pending' && onRentalPage() && Date.now() < deadline) {
      const result = read();
      if (result) return result;
      await pause();
    }
    throw new Error('The rental controls are not ready.');
  }

  function disabled(node) {
    return node.disabled || node.classList.contains('is-disabled') || node.getAttribute('aria-disabled') === 'true';
  }

  function expansionControl() {
    const area = document.querySelector('.needExpand');
    if (!area) return null;
    const selector = '[role="switch"], input[type="checkbox"]';
    return area.matches(selector) ? area : area.querySelector(selector);
  }

  function expanded(control) {
    if (!control) return false;
    return control.getAttribute('role') === 'switch' ? control.getAttribute('aria-checked') === 'true' : control.checked;
  }

  function diskMatches(gb) {
    const control = expansionControl();
    const field = document.querySelector('.disk-size input');
    if (!control) return false;
    if (gb === 0) return !expanded(control) && (!field || !field.value || Number(field.value) === 0);
    const actual = field?.getAttribute('aria-valuenow');
    return expanded(control) && field && Number(field.value) === gb && (actual === null || Number(actual) === gb);
  }

  async function clearExpansion() {
    const control = await waitFor(expansionControl);
    if (expanded(control)) {
      if (disabled(control)) return false;
      control.click();
    }
    return waitFor(() => diskMatches(0));
  }

  async function setExpansion() {
    const control = await waitFor(expansionControl);
    if (disabled(control)) return false;
    if (!expanded(control)) control.click();
    const field = await waitFor(() => expanded(expansionControl()) && document.querySelector('.disk-size input'));
    // Read the limits on this machine's order page, even if the market snapshot has changed.
    const max = field.getAttribute('max') || field.getAttribute('aria-valuemax');
    const min = field.getAttribute('min') || field.getAttribute('aria-valuemin') || '0';
    const upper = max === null ? NaN : Math.floor(Number(max));
    const lower = Math.ceil(Number(min));
    if (!Number.isSafeInteger(upper) || !Number.isSafeInteger(lower) || lower < 0 || upper < lower ||
        disabled(field) || field.readOnly) {
      await clearExpansion();
      return false;
    }
    if (size < lower) {
      state.minGb = lower;
      state.maxGb = upper;
      await clearExpansion();
      return false;
    }
    state.expansionGb = Math.min(size, upper);
    if (state.expansionGb === 0) return clearExpansion();
    if (diskMatches(state.expansionGb)) return true;
    field.value = String(state.expansionGb);
    field.dispatchEvent(new Event('input', { bubbles: true }));
    field.dispatchEvent(new Event('change', { bubbles: true }));
    await pause();
    if (diskMatches(state.expansionGb)) return true;
    await clearExpansion();
    return false;
  }

  function selected() {
    const field = document.querySelector('.basic-image .el-cascader input');
    if (!field) return false;
    const path = field.value.split('/').map(normalize);
    return path.length === 4 && path.every(matches);
  }

  function dropdown() {
    if (!input || !input.isConnected) return null;
    const field = input.closest('.el-cascader');
    const id = field.getAttribute('aria-describedby') || field.getAttribute('aria-controls');
    const popup = id ? document.getElementById(id) : document.querySelector('.el-cascader__dropdown.cascadeHeight');
    return popup && popup.matches('.el-cascader__dropdown') && popup.getAttribute('aria-hidden') !== 'true' &&
      popup.getClientRects().length ? popup : null;
  }

  async function options(level) {
    return waitFor(() => {
      const menu = dropdown()?.querySelectorAll('.el-cascader-menu')[level];
      if (!menu) return null;
      const nodes = [...menu.querySelectorAll('.el-cascader-node')];
      if (!nodes.length) return null;
      return nodes.filter(node => !disabled(node)).map(node => ({
        node, text: normalize(node.querySelector('.el-cascader-node__label')?.textContent || '')
      }));
    });
  }

  async function choose(option) {
    if (!option || state.status !== 'pending' || !onRentalPage()) return false;
    if (!option.node.classList.contains('in-active-path')) option.node.click();
    await pause();
    return true;
  }

  async function selectImage() {
    let tabClicked = false;
    input = await waitFor(() => {
      const field = document.querySelector('.basic-image .el-cascader input');
      if (field && field.getClientRects().length && !disabled(field)) return field;
      const tab = document.querySelector('.radio input[type="radio"][value="basicImage"]');
      if (!tabClicked && tab && !tab.checked && !disabled(tab)) {
        tabClicked = true;
        tab.click();
      }
      return null;
    });
    if (selected()) return true;
    if (!dropdown()) input.click();
    if (!await choose((await options(0)).find(item => matches(item.text, 0)))) return false;
    if (!await choose((await options(1)).find(item => matches(item.text, 1)))) return false;

    const systems = (await options(2)).filter(item => matches(item.text, 2));
    const preferred = item => /^(?:python|py)?3\.10(?:\.\d+)?ubuntu/.test(item.text);
    systems.sort((a, b) => Number(preferred(b)) - Number(preferred(a)));
    for (const system of systems) {
      if (!await choose(system)) return false;
      const match = (await options(3)).find(item => matches(item.text, 3));
      if (match) return choose(match);
    }
    return false;
  }

  async function apply() {
    if (size === 0 && !await clearExpansion()) {
      stop('diskUnavailable');
      return;
    }
    if (!await selectImage()) {
      if (state.status === 'pending' && onRentalPage() && dropdown()) input.click();
      if (size > 0) await clearExpansion();
      stop('unavailable');
      return;
    }
    await waitFor(selected);
    if (size > 0 && !await setExpansion()) {
      stop('diskUnavailable');
      return;
    }
    await waitFor(() => selected() && diskMatches(state.expansionGb));
    stop('applied');
  }

  apply().catch(() => {
    if (state.status === 'pending' && onRentalPage()) {
      if (dropdown()) input.click();
      const control = expansionControl();
      if (expanded(control) && !disabled(control)) control.click();
    }
    stop('manual');
  });
  return state;
})
