(() => {
  'use strict';

  const $ = id => document.getElementById(id);
  const emptySnapshot = {
    rows: [], regions: [], models: [], events: [], lastSuccess: 0, currentCount: 0,
    account: {}, monitor: {}, filters: {}, notifications: {}
  };
  let snapshot = emptySnapshot;
  let activeDialog = null;
  let filtersRestored = false;

  function native(method, ...args) {
    const bridge = window.MonitorNative;
    if (bridge && typeof bridge[method] === 'function') bridge[method](...args);
  }

  function element(tag, text, className) {
    const node = document.createElement(tag);
    if (text !== undefined && text !== null) node.textContent = String(text);
    if (className) node.className = className;
    return node;
  }

  function button(text, action, className) {
    const item = element('button', text, className);
    item.type = 'button';
    item.addEventListener('click', action);
    return item;
  }

  function price(value) {
    return (value / 1000).toFixed(3).replace(/0+$/, '').replace(/\.$/, '.00');
  }

  function time(value) {
    return new Date(value).toLocaleTimeString('zh-CN', { hour12: false });
  }

  function priceLimit() {
    const input = $('maxPrice');
    const value = input.value.trim() === '' ? 0 : input.valueAsNumber;
    const valid = input.validity.valid && Number.isFinite(value) && value >= 0;
    $('priceError').hidden = valid;
    return valid ? Math.round(value * 1000) : null;
  }

  function refreshInterval() {
    const input = $('interval');
    if (!input.validity.valid || !Number.isInteger(input.valueAsNumber)) {
      input.reportValidity();
      return null;
    }
    return input.valueAsNumber;
  }

  function selectOptions(select, options, selected) {
    const existing = Array.from(select.options, item => [item.value, item.text]);
    if (JSON.stringify(existing) !== JSON.stringify(options)) {
      select.replaceChildren(...options.map(([value, name]) => {
        const option = element('option', name);
        option.value = value;
        return option;
      }));
    }
    if (options.some(([value]) => value === selected)) select.value = selected;
  }

  function renderOptions(selectedModel = $('model').value, selectedRegion = $('region').value) {
    const models = Array.from(new Set([...snapshot.models, ...snapshot.rows.map(row => row.model)]));
    if (selectedModel && selectedModel !== '@cpu' && selectedModel !== '@gpu' && !models.includes(selectedModel)) {
      models.push(selectedModel);
    }
    models.sort((a, b) => a.localeCompare(b, 'zh-CN', { numeric: true }));
    selectOptions($('model'), [['', '全部型号'], ['@gpu', '全部 GPU'], ['@cpu', '全部 CPU'],
      ...models.map(model => [model, model])], selectedModel);
    const regions = snapshot.regions.map(region => [region.id, region.name]);
    if (selectedRegion && !regions.some(([id]) => id === selectedRegion)) regions.push([selectedRegion, selectedRegion]);
    selectOptions($('region'), [['', '全部地区'], ...regions], selectedRegion);
  }

  function matches(item) {
    const region = $('region').value;
    const model = $('model').value;
    if (region && item.regionId !== region) return false;
    if (model === '@gpu' && item.cpu || model === '@cpu' && !item.cpu) return false;
    if (model && model !== '@gpu' && model !== '@cpu' && item.model !== model) return false;
    const terms = $('keywords').value.toLowerCase().split(/[\s,，、;；]+/).filter(Boolean);
    return terms.length === 0 || terms.some(term => item.model.toLowerCase().includes(term));
  }

  function sortOffers(offers) {
    return offers.slice().sort((a, b) => {
      const priceA = a.priceMilli === null ? Infinity : a.priceMilli;
      const priceB = b.priceMilli === null ? Infinity : b.priceMilli;
      return priceA - priceB || b.idle - a.idle || a.id.localeCompare(b.id);
    });
  }

  function quote(row, limit) {
    const offers = sortOffers(row.offers.filter(offer => limit === 0 ||
      offer.priceMilli !== null && offer.priceMilli <= limit));
    const known = offers.find(offer => offer.priceMilli !== null);
    const idle = row.quotesComplete ? offers.reduce((sum, offer) => sum + offer.idle, 0)
      : limit === 0 ? row.idle : 0;
    return { row, offers, price: known ? known.priceMilli : null, idle,
      currentIdle: row.current && limit !== null ? idle : 0,
      uncertain: row.current && row.idle > 0 && (!row.quotesComplete ||
        row.offers.some(offer => offer.priceMilli === null)) };
  }

  function stateLabel(item) {
    const row = item.row;
    if (!row.current) return '旧数据';
    if (row.total === 0) return '无资源';
    if (item.currentIdle > 0) return row.cpu ? '可租' : '有卡';
    if (row.idle > 0) return '暂无可租';
    return row.cpu ? '无余量' : '无卡';
  }

  function renderAccount() {
    const account = snapshot.account;
    const monitor = snapshot.monitor;
    const notifications = snapshot.notifications || {};
    $('accountState').textContent = account.text || '未登录';
    $('accountState').className = 'account-state' + (account.loggedIn ? ' success' : account.expired ? ' expired' : '');
    $('accountHint').textContent = account.hint || '在 AutoDL 官方页面完成登录。';
    $('login').textContent = account.loggedIn ? '切换 / 重新登录' : '登录 AutoDL';
    $('login').disabled = Boolean(monitor.busy);
    $('logout').disabled = !account.loggedIn;
    $('manual').disabled = Boolean(monitor.busy);
    $('remember').checked = account.remember !== false;
    $('start').textContent = monitor.running ? '暂停监控' : '开始监控';
    $('start').disabled = Boolean(monitor.busy && !monitor.running);
    $('refresh').disabled = Boolean(monitor.busy);
    $('monitorStatus').textContent = monitor.problem || (monitor.status || '等待开始') + (monitor.background ? ' · 后台运行' : '');
    $('footerStatus').textContent = monitor.status || '等待开始';
    $('notify').checked = notifications.enabled !== false;
    $('notificationHint').hidden = notifications.enabled === false || notifications.available !== false;
    $('lastSuccess').textContent = snapshot.lastSuccess ? `上次成功 ${time(snapshot.lastSuccess)}` : '尚未获取库存';
    clock(monitor.next);
  }

  function metric(name, value) {
    const node = element('div', null, 'metric');
    node.append(element('strong', value), element('span', name));
    return node;
  }

  function renderBanner(items, limit) {
    const monitor = snapshot.monitor;
    const found = items.filter(item => item.currentIdle > 0);
    const gpu = found.filter(item => !item.row.cpu).reduce((sum, item) => sum + item.currentIdle, 0);
    const cpu = found.filter(item => item.row.cpu).reduce((sum, item) => sum + item.currentIdle, 0);
    const scope = snapshot.regions.filter(region => !$('region').value || region.id === $('region').value);
    const failures = scope.filter(region => region.error).length;
    const current = scope.filter(region => region.current).length;
    const uncertain = items.some(item => item.uncertain);
    const standardPrice = found.some(item => item.price !== null && !item.row.accountLevelKnown);
    let title = '等待开始监控';
    let detail = '登录 AutoDL 后选择监控条件并开始。';
    let tone = 'neutral';

    if (limit === null) {
      title = '请输入有效价格';
      detail = '最高单价留空或填写 0 表示不限。';
      tone = 'warning';
    } else if (found.length > 0) {
      title = limit > 0 ? '有符合价位的算力' : '有可租算力';
      detail = `${found.length} 组型号与地区符合当前条件`;
      tone = 'positive';
    } else if (monitor.problem || failures > 0 || limit > 0 && uncertain) {
      title = limit > 0 && uncertain ? '正在确认可租报价' : '部分数据待更新';
      detail = monitor.problem || '查询失败或部分报价暂缺，等待下轮刷新。';
      tone = 'warning';
    } else if (current > 0) {
      title = '暂无符合条件的算力';
      detail = monitor.running ? '持续监控中，有符合条件的余量时将在这里提示。' : '可立即刷新获取最新余量。';
    } else if (monitor.busy) {
      title = '正在查询算力市场';
      detail = '正在获取公开地区的库存及按时报价。';
    } else if (snapshot.lastSuccess) {
      title = '等待最新库存';
      detail = '请开始监控或立即刷新。';
    }
    if (failures && found.length) detail += ` · ${failures} 个地区查询失败`;
    if (standardPrice) detail += ' · 会员等级待确认，显示普通报价';
    if (uncertain && found.length && limit === 0) detail += ' · 部分报价待确认';
    $('banner').className = `banner ${tone}`;
    $('headline').textContent = title;
    $('bannerDetail').textContent = detail;
    $('metrics').replaceChildren(metric('GPU 空闲 / 张', gpu), metric('CPU 空闲 / 单元', cpu));
  }

  function rent(id) {
    const limit = priceLimit();
    if (limit === null) return;
    if ($('machineDialog').open) $('machineDialog').close();
    native('rent', id, limit);
  }

  function renderMachineList() {
    if (!activeDialog) return;
    const limit = priceLimit();
    const row = snapshot.rows.find(item => item.regionId === activeDialog.regionId && item.model === activeDialog.model);
    const list = $('machineList');
    $('machineTitle').textContent = `${activeDialog.model} · ${activeDialog.region}`;
    $('machineHint').textContent = '按量单价 · 点击主机后前往 AutoDL 官方页面确认租用。';
    const item = row && limit !== null ? quote(row, limit) : null;
    if (!item || !row.current || !row.quotesComplete || item.offers.length === 0) {
      list.replaceChildren(element('p', '当前条件下暂无可租主机，请刷新库存。', 'empty'));
      return;
    }
    if (!row.accountLevelKnown) $('machineHint').textContent += ' 会员等级待确认。';
    list.replaceChildren(...item.offers.map(offer => {
      const machine = element('div', null, 'machine');
      const name = element('div');
      const range = offer.maxExpansionGb == null ? '扩容上限待确认'
        : offer.maxExpansionGb === 0 ? '不可扩容' : `可扩容 0–${offer.maxExpansionGb} GB`;
      name.append(element('b', offer.alias), element('p', `${offer.id} · 空闲 ${offer.idle} / ${offer.total} · ${range}`));
      machine.append(name,
        element('div', offer.priceMilli === null ? '待确认' : `¥${price(offer.priceMilli)}/时`, 'machine-price'),
        button('去租用', () => rent(offer.id), 'primary'));
      return machine;
    }));
  }

  function showMachines(row) {
    activeDialog = { model: row.model, region: row.region, regionId: row.regionId };
    renderMachineList();
    $('machineDialog').showModal();
  }

  function renderRows(items, limit) {
    const lowPrice = $('lowPrice').checked;
    const onlyAvailable = $('onlyAvailable').checked;
    const visible = (limit === null ? [] : items.filter(item =>
      (limit === 0 && !onlyAvailable) || item.currentIdle > 0)).sort((a, b) => {
      if (a.row.current !== b.row.current) return a.row.current ? -1 : 1;
      const order = lowPrice ? (a.price === null ? Infinity : a.price) - (b.price === null ? Infinity : b.price)
        : b.idle - a.idle;
      return order || a.row.model.localeCompare(b.row.model, 'zh-CN', { numeric: true }) ||
        a.row.region.localeCompare(b.row.region, 'zh-CN');
    });
    $('idleHeading').textContent = limit > 0 ? '符合 / 总量' : '空闲 / 总量';
    $('rowCount').textContent = `${visible.length} 项`;
    const table = $('inventoryRows');
    const fragment = document.createDocumentFragment();

    for (const item of visible) {
      const row = item.row;
      const entry = element('tr', null, !row.current ? 'stale' : item.currentIdle > 0 ? 'available' : '');
      const memory = row.cpu || row.memoryBytes <= 0 ? '—' : `${Number((row.memoryBytes / (1024 ** 3)).toFixed(1))} GB`;
      const idle = element('td');
      idle.dataset.label = limit > 0 ? '符合 / 总量' : '空闲 / 总量';
      idle.append(element('strong', item.idle), element('span', ` / ${row.total}`, 'total'));
      const quoteCell = element('td', item.price !== null ? price(item.price) : item.uncertain ? '待确认' : '—', 'price');
      quoteCell.dataset.label = '元/时';
      quoteCell.title = row.quoteError || (!row.accountLevelKnown && item.price !== null ? '普通报价，会员等级待确认' : '');
      const state = element('td', stateLabel(item), 'state-label');
      state.title = row.checkedAt ? `查询时间 ${time(row.checkedAt)}` : '';
      const actionCell = element('td');
      if (row.current && row.quotesComplete && item.offers.length > 0) {
        const actions = element('div', null, 'row-actions');
        actions.append(button('明细', () => showMachines(row)),
          button('去租用', () => rent(item.offers[0].id), 'rent-button'));
        actionCell.append(actions);
      } else actionCell.textContent = '—';

      const memoryCell = element('td', memory);
      memoryCell.dataset.label = '显存';
      entry.append(element('td', row.model, 'model-name'), element('td', row.region),
        memoryCell, idle, quoteCell, state, actionCell);
      fragment.append(entry);
    }
    if (!visible.length) {
      const entry = element('tr');
      const message = element('td', snapshot.rows.length ? '当前筛选条件下暂无数据' : '尚未获取库存', 'empty');
      message.colSpan = 7;
      entry.append(message);
      fragment.append(entry);
    }
    table.replaceChildren(fragment);
  }

  function renderHistory(limit) {
    const events = limit === null ? [] : snapshot.events.filter(event => matches(event) &&
      (limit === 0 || event.priceMilli !== null && event.priceMilli <= limit)).slice(0, 50);
    $('eventCount').textContent = `${events.length} 条`;
    const nodes = events.map(event => {
      const node = element('div', null, 'event');
      const units = event.cpu ? '单元' : '张';
      const amount = event.priceMilli === null ? '报价待确认' : `¥${price(event.priceMilli)}/时`;
      node.append(element('div', `${event.model} · ${event.region}`, 'event-name'),
        element('div', `可租 ${event.idle} ${units} · ${amount}`, 'event-detail'),
        element('div', time(event.time), 'event-time'));
      return node;
    });
    if (!nodes.length) nodes.push(element('p', '暂无符合条件的记录', 'empty'));
    $('events').replaceChildren(...nodes);
  }

  function renderMarket() {
    const limit = priceLimit();
    const items = snapshot.rows.filter(matches).map(row => quote(row, limit === null ? 0 : limit));
    renderBanner(items, limit);
    renderRows(items, limit);
    renderHistory(limit);
    if ($('machineDialog').open) renderMachineList();
  }

  function clock(seconds) {
    const monitor = snapshot.monitor;
    $('nextRefresh').textContent = monitor.busy ? '正在查询' : monitor.running && seconds >= 0
      ? `${seconds} 秒后刷新` : monitor.running ? '等待下一轮' : '自动刷新已停止';
  }

  function render(next) {
    snapshot = next;
    $('rentalSummary').textContent = next.rentalSummary || '';
    if (!filtersRestored) {
      const filters = next.filters || {};
      renderOptions(filters.model || '', filters.region || '');
      $('keywords').value = filters.keywords || '';
      $('maxPrice').value = filters.maximumInput || '';
      $('onlyAvailable').checked = Boolean(filters.onlyAvailable);
      $('lowPrice').checked = Boolean(filters.lowPrice);
      $('interval').value = next.monitor.interval || 30;
      filtersRestored = true;
    } else renderOptions();
    renderAccount();
    renderMarket();
  }

  function sendFilter() {
    native('updateFilter', $('model').value, $('keywords').value, $('region').value,
      $('maxPrice').value, priceLimit() !== null, $('onlyAvailable').checked, $('lowPrice').checked);
  }

  for (const id of ['model', 'keywords', 'region', 'maxPrice', 'onlyAvailable', 'lowPrice']) {
    const changed = () => { renderMarket(); sendFilter(); };
    $(id).addEventListener('input', changed);
    $(id).addEventListener('change', changed);
  }
  $('start').addEventListener('click', () => {
    if (snapshot.monitor.running) native('pause');
    else {
      const seconds = refreshInterval();
      if (seconds !== null && priceLimit() !== null) { sendFilter(); native('start', seconds); }
    }
  });
  $('refresh').addEventListener('click', () => {
    const seconds = refreshInterval();
    if (seconds !== null && priceLimit() !== null) { sendFilter(); native('refresh', seconds); }
  });
  $('login').addEventListener('click', () => native('login'));
  $('logout').addEventListener('click', () => native('logout'));
  $('remember').addEventListener('change', () => native('remember', $('remember').checked));
  $('notify').addEventListener('change', () => native('notifications', $('notify').checked));
  $('backgroundSettings').addEventListener('click', () => native('backgroundSettings'));
  $('manual').addEventListener('click', () => native('manualAuthorization'));
  $('openMarket').addEventListener('click', () => native('openMarket'));
  const rentalDialog = $('rentalDialog');
  $('rentalSettings').addEventListener('click', () => {
    const frame = document.createElement('iframe');
    frame.title = '租用环境';
    frame.src = 'rental-settings.html';
    rentalDialog.replaceChildren(frame);
    rentalDialog.showModal();
  });
  rentalDialog.addEventListener('close', () => rentalDialog.replaceChildren());
  window.addEventListener('message', event => {
    if (!rentalDialog.open || event.origin !== location.origin ||
        event.source !== rentalDialog.firstElementChild?.contentWindow) return;
    const message = event.data;
    if (!message) return;
    if (message.type === 'load') native('loadRentalSettings');
    else if (message.type === 'save') native('saveRentalSettings', JSON.stringify(message.preset));
    else if (message.type === 'close') rentalDialog.close();
  });
  function rentalSettings(message) {
    if (rentalDialog.open) rentalDialog.firstElementChild.contentWindow.postMessage(message, location.origin);
  }
  $('closeMachines').addEventListener('click', () => $('machineDialog').close());
  $('machineDialog').addEventListener('close', () => { activeDialog = null; });

  window.monitor = { render, clock, rentalSettings };
  native('ready');
})();
