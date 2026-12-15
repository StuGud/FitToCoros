(action, name, size) => {
  // Only act on the user's own activities page on the production Training Hub.
  if (window !== window.top || !/^https:\/\/(t|training(?:cn|eu|sg)?)\.coros\.com$/.test(location.origin) ||
      !/^\/admin\/views\/activities\/?$/.test(location.pathname)) {
    return action === 'input' ? null : false;
  }
  const visible = el => el && el.getClientRects().length > 0 && getComputedStyle(el).visibility !== 'hidden';
  const enabled = el => visible(el) && !el.disabled && el.getAttribute('aria-disabled') !== 'true'
                      && !el.classList.contains('arco-btn-disabled');
  const single = nodes => nodes.length === 1 ? nodes[0] : null;
  const controls = 'button, [role="button"], .arco-btn';
  const findButton = el => el.closest(controls);
  let buttons = [...document.querySelectorAll('.iconicon_jichutubiao_daorushuju')]
    .map(findButton).filter(enabled);
  if (!buttons.length) {
    buttons = [...document.querySelectorAll(controls)].filter(el =>
      enabled(el) && /^(导入数据|匯入資料|import data)$/i.test(el.innerText.trim()));
  }
  const open = single(buttons);
  const dialogs = [...document.querySelectorAll('[popper-class~="activity-import-dialog"], .activity-import-dialog')].filter(visible);
  const dialog = single(dialogs);
  if (action === 'ready') return !!open && !dialogs.length;
  if (action === 'open') {
    if (!open || dialogs.length) return false;
    open.click();
    return true;
  }
  if (action === 'uploading') return !!dialog && visible(dialog.querySelector('.uploading')) === true;
  const input = dialog && single([...dialog.querySelectorAll('input[type="file"]')].filter(el =>
     !el.disabled && el.accept.toLowerCase().split(',').map(v => v.trim()).includes('.fit')));
  if (action === 'input') return input && !input.files.length ? input : null;
  if (action === 'submit' && input && input.files.length === 1) {
    const file = input.files[0];
    if (file.name !== name || file.size !== size || !/\.fit$/i.test(name)) return false;
    let submit = single([...dialog.querySelectorAll('.footer-btn.arco-btn-primary, button.arco-btn-primary')].filter(enabled));
    if (!submit) submit = single([...dialog.querySelectorAll('button.footer-btn')].filter(el =>
        enabled(el) && /^(上传|上傳|upload)$/i.test(el.innerText.trim())));
    if (!submit) return false;
    submit.click();
    return true;
  }
  return false;
}
