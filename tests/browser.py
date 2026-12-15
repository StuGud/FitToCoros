"""Offline Chromium integration test. Uses only local, synthetic page and file data."""
import json
import os
from pathlib import Path
import shutil
from tempfile import TemporaryDirectory

from playwright.sync_api import sync_playwright

HERE = Path(__file__).resolve().parent
SOURCE = HERE.parent / "src" / "actions.js"
URL = "https://t.coros.com/admin/views/activities"
MOCK = """<!doctype html><html lang="zh"><head><meta charset="utf-8"></head>
<body>
<div style="display:none"><button class="footer-btn arco-btn arco-btn-primary" id="decoy">上传</button></div>
<input id="unrelated" type="file" accept=".fit" hidden>
<button id="open" class="arco-btn arco-btn-secondary">
  <span class="iconfont iconicon_jichutubiao_daorushuju text-14 text-gray-300 mr-10"></span>
  <span>导入数据</span>
</button>
<button id="export" class="arco-btn"><span class="iconfont iconicon_jichutubiao_daochushuju"></span>导出数据</button>
<template id="dialog">
  <div class="arco-modal-container" popper-class="activity-import-dialog" role="dialog">
    <div class="arco-modal-body">
      <div class="choose"><div class="before-upload">
        <div class="file-choose flex items-center justify-center">
          <div class="flex-none flex items-center justify-center choose-btn">
            <div class="file-name">选择文件</div>
            <input id="target" type="file" class="cursor-pointer" accept=".zip,.fit,.gz,.tcx"
              style="position:absolute; top:1px; opacity:0">
          </div>
        </div>
      </div></div>
    </div>
    <div class="arco-modal-footer">
      <button class="arco-btn arco-btn-secondary mr-20 footer-btn" id="cancel">取消</button>
      <button class="arco-btn arco-btn-primary footer-btn" id="upload" disabled>上传</button>
    </div>
  </div>
</template>
<script>
window.state = {opens:0, changes:0, sent:0, bad:0};
const byId = x=>document.getElementById(x);
document.addEventListener("click", e=>{
  if (["export","cancel","decoy"].includes(e.target.closest("button")?.id)) state.bad++;
});
byId("open").onclick = ()=>{
  state.opens++;
  document.body.appendChild(byId("dialog").content.cloneNode(true));
  byId("target").onchange = e=>{
    const f=e.target.files[0];
    state.changes++;
    state.file = [f.name, f.size];
    queueMicrotask(()=>{
      document.querySelector(".file-name").textContent = f.name;
      byId("upload").disabled=false;
    });
  };
  byId("upload").onclick = ()=>{
    state.sent++;
    document.querySelector("[popper-class=activity-import-dialog]").innerHTML =
    '<div class="flex flex-col items-center uploading"><div class="progress-text">正在上传 (0%)</div></div>';
  };
};
</script></body></html>"""


def exercise(page, cdp, path, code):
    name = path.name
    size = path.stat().st_size

    def invoke(action, filename=name, length=size):
        args = ",".join(json.dumps(v, ensure_ascii=False) for v in (action, filename, length))
        return f"({code})({args})"

    def run(*args):
        return page.evaluate(invoke(*args))

    def input_object():
        result = cdp.send("Runtime.evaluate", {"expression": invoke("input"), "returnByValue": False})
        assert "exceptionDetails" not in result, result
        return result["result"].get("objectId")

    page.goto(URL)
    assert run("ready") is True, "No import button recognized"
    page.evaluate("document.querySelector('#open').style.display='none'")
    assert not run("ready"), "Hidden import button was treated as ready"
    page.evaluate("document.querySelector('#open').style.display=''")
    assert not input_object(), "An unrelated file picker was chosen before the modal opened"
    assert not run("uploading")
    assert run("open") is True
    page.wait_for_selector("[popper-class=activity-import-dialog]", timeout=1500)
    assert not run("submit"), "Submitted an empty selection"
    obj = input_object()
    assert obj, "File input not found"
    try:
        assert cdp.send("Runtime.callFunctionOn", {
            "objectId": obj, "functionDeclaration": "function() {return this.id}"
        })["result"]["value"] == "target", "Unrelated file picker selected"
        cdp.send("DOM.setFileInputFiles", {"objectId": obj, "files": [str(path)]})
    finally:
        cdp.send("Runtime.releaseObject", {"objectId": obj})
    page.wait_for_function("window.state.changes === 1 && !document.querySelector('#upload').disabled", timeout=2000)
    assert page.evaluate("window.state.file") == [name, size]
    assert not run("submit", "wrong.fit", size)
    assert not run("submit", name, size + 1)
    page.evaluate("document.querySelector('#upload').disabled=true")
    assert not run("submit"), "Disabled button"
    page.evaluate("document.querySelector('#upload').disabled=false")
    assert run("submit") is True, "Submit rejected"
    assert run("uploading") is True, "Missing progress"
    assert not run("submit"), "Repeated submit"
    assert page.evaluate("window.state") == dict(opens=1, changes=1, sent=1, bad=0, file=[name, size])
    print("PASS  activity import, hidden controls, disabled/incorrect selections, CDP file change, upload progress")

    for url in ("https://t.coros.com/login", "https://t.coros.com.evil.invalid/admin/views/activities"):
        page.goto(url)
        assert not run("ready"), url
        assert not run("open"), url
        assert page.evaluate("window.state.opens") == 0
        page.evaluate("document.getElementById('open').click()")
        assert not input_object(), url
        assert not run("submit"), url
        page.evaluate("document.querySelector('[popper-class=activity-import-dialog]').innerHTML = '<div class=uploading>Wait</div>'")
        assert not run("uploading"), url
        print("PASS  rejected", url)


def main():
    source = SOURCE.read_text(encoding="utf-8-sig").strip().rstrip(";")
    with TemporaryDirectory(dir=HERE) as tmp, sync_playwright() as pw:
        path = Path(tmp) / "骑行 Sam's 早晨.FIT"
        path.write_bytes(b"\x0e" + bytes(7) + b".FIT" + bytes(24576))
        executable = os.environ.get("CHROMIUM") or shutil.which("chromium")
        browser = pw.chromium.launch(executable_path=executable, headless=True)
        try:
            context = browser.new_context(service_workers="block")
            context.route("**/*", lambda route: route.fulfill(status=200, content_type="text/html", body=MOCK))
            page = context.new_page()
            cdp = context.new_cdp_session(page)
            exercise(page, cdp, path, source)
        finally:
            browser.close()


if __name__ == "__main__":
    main()
