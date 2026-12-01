// nsgVaultSync – the steps of a running sync: asks /sync/status/{id} every second and draws them; when the run is over, the page loads
// again (the server draws the result and the form). Without script the page reloads itself every few seconds (meta refresh below).
(function () {
  const card = document.querySelector('[data-run][data-running="true"]');
  if (!card) return;
  const id = card.getAttribute('data-run');
  const list = card.querySelector('[data-steps]');

  function draw(snapshot) {
    if (!list) return;
    const tone = { Done: 'mat-timeline__ok', Warning: 'mat-timeline__warn', Failed: 'mat-timeline__error' };
    list.replaceChildren(...snapshot.steps.map((step) => {
      const li = document.createElement('li');
      li.dataset.state = step.state;
      if (tone[step.state]) li.className = tone[step.state];
      const label = document.createElement('span');
      label.textContent = step.label;
      li.append(label);
      if (step.state === 'Running') {
        const spin = document.createElement('span');
        spin.className = 'mat-spinner mat-spinner--sm';
        spin.setAttribute('aria-hidden', 'true');
        li.append(spin);
      }
      if (step.detail) {
        const detail = document.createElement('span');
        detail.className = 'nsv-step__detail';
        detail.textContent = step.detail;
        li.append(detail);
      }
      return li;
    }));
  }

  async function poll() {
    try {
      const res = await fetch('/sync/status/' + encodeURIComponent(id), { headers: { Accept: 'application/json' }, cache: 'no-store' });
      if (res.ok) {
        const snapshot = await res.json();
        draw(snapshot);
        if (snapshot.finished) {
          location.replace('/Sync?run=' + encodeURIComponent(id));
          return;
        }
      } else if (res.status === 404) {
        location.replace('/Sync?run=' + encodeURIComponent(id));
        return;
      }
    } catch {
      // the next try
    }
    setTimeout(poll, 1000);
  }

  setTimeout(poll, 500);
})();
