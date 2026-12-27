(function (expectedPath) {
  'use strict';

  const onRentalPage = () => window.top === window &&
    (location.origin === 'https://www.autodl.com' || location.origin === 'https://autodl.com') &&
    expectedPath.startsWith('/create/') && location.pathname.replace(/\/$/, '') === expectedPath;
  if (!onRentalPage()) return 'manual';

  const previous = window.__autoDlRentalPreset;
  if (previous && previous.path === expectedPath) return previous.status;
  const state = { path: expectedPath, status: 'pending' };
  window.__autoDlRentalPreset = state;
  const deadline = Date.now() + 15000;
  const pause = () => new Promise(resolve => setTimeout(resolve, 80));
  const normalize = text => text.toLowerCase().replace(/[\s()（）]/g, '');
  const framework = text => /^miniconda3?$/.test(text);
  const version = text => /^(?:mini)?conda3$/.test(text);
  const ubuntu = text => /^(?:python|py)?3\.\d+(?:\.\d+)?ubuntu22\.04$/.test(text);
  const cuda = text => /^(?:cuda)?11\.8(?:\.0)?$/.test(text);
  let input;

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
    return control.getAttribute('role') === 'switch' ? control.getAttribute('aria-checked') === 'true' : control.checked;
  }

  function noExpansion() {
    const control = expansionControl();
    const size = document.querySelector('.disk-size input');
    return control && !expanded(control) && (!size || !size.value || Number(size.value) === 0);
  }

  function selected() {
    const field = document.querySelector('.basic-image .el-cascader input');
    if (!field) return false;
    const path = field.value.split('/').map(normalize);
    return path.length === 4 && framework(path[0]) && version(path[1]) && ubuntu(path[2]) && cuda(path[3]);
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
    if (!await choose((await options(0)).find(item => framework(item.text)))) return false;
    if (!await choose((await options(1)).find(item => version(item.text)))) return false;

    const systems = (await options(2)).filter(item => ubuntu(item.text));
    // Prefer AutoDL's Python 3.10 image, but keep Ubuntu and CUDA exact on every branch.
    const preferred = item => /^(?:python|py)?3\.10(?:\.\d+)?ubuntu22\.04$/.test(item.text);
    systems.sort((a, b) => Number(preferred(b)) - Number(preferred(a)));
    for (const system of systems) {
      if (!await choose(system)) return false;
      const match = (await options(3)).find(item => cuda(item.text));
      if (match) return choose(match);
    }
    return false;
  }

  async function apply() {
    const disk = await waitFor(expansionControl);
    if (expanded(disk) && !disabled(disk)) disk.click();
    await waitFor(noExpansion);
    if (!await selectImage()) {
      if (state.status === 'pending' && onRentalPage() && dropdown()) input.click();
      stop('unavailable');
      return;
    }
    await waitFor(() => selected() && noExpansion());
    stop('applied');
  }

  apply().catch(() => {
    if (state.status === 'pending' && onRentalPage() && dropdown()) input.click();
    stop('manual');
  });
  return state.status;
})
