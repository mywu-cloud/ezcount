// 小帳房官網: the chart in the mock screen and the 線上體驗 mini app.
// Everything stays in this page's memory: nothing is sent, nothing is stored. Amounts are whole
// NT dollars kept as digit strings and added with BigInt, never floating point.
(function () {
  "use strict";

  // ---------- hero chart ----------
  var trend = [["7月", 62, 44], ["8月", 70, 52], ["9月", 58, 49], ["10月", 80, 47], ["11月", 74, 60], ["12月", 92, 48]];
  var bars = document.getElementById("bars");
  if (bars) {
    trend.forEach(function (m) {
      var col = el("div", "col");
      var pair = el("div", "pair");
      [["inc", m[1]], ["exp", m[2]]].forEach(function (b) {
        var bar = el("i", b[0]);
        bar.style.height = b[1] + "%"; // CSSOM: allowed by the CSP, unlike style attributes
        pair.appendChild(bar);
      });
      col.appendChild(pair);
      col.appendChild(el("span", null, m[0]));
      bars.appendChild(col);
    });
  }

  var app = document.getElementById("app");
  if (!app) return;

  // ---------- rules (same as Core.Accounting.QuickEntryRules) ----------
  var CATS = {
    income: [["銷貨收入", "銷貨收入"], ["勞務收入", "勞務收入"], ["利息收入", "利息收入"], ["其他收入", "其他收入"]],
    expense: [["進貨", "進貨"], ["店面租金", "租金支出"], ["水電瓦斯", "水電瓦斯費"], ["薪資", "薪資支出"], ["運費", "運費"],
      ["交通", "旅費"], ["餐敘", "交際費"], ["文具用品", "文具用品"], ["電話網路", "郵電費"], ["其他", "其他費用"]],
  };
  var METHODS = [["cash", "現金"], ["bank", "銀行存款"], ["card", "信用卡"]];
  var LIMIT = 20; // 試用版每個帳套 20 筆; 作廢不釋放名額

  function payAccount(method, kind) {
    if (method === "cash") return "現金";
    if (method === "bank") return "銀行存款";
    return kind === "income" ? "應收帳款－信用卡" : "應付帳款－信用卡";
  }

  function posting(kind, catIndex, method) {
    var cat = CATS[kind][catIndex];
    var money = payAccount(method, kind);
    return kind === "expense"
      ? { debit: cat[1], credit: money, type: "支出傳票", label: cat[0] }
      : { debit: money, credit: cat[1], type: "收入傳票", label: cat[0] };
  }

  // ---------- helpers ----------
  function el(tag, cls, text) {
    var e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text !== undefined) e.textContent = text;
    return e;
  }
  function fmt(big) {
    var neg = big < 0n;
    var s = (neg ? -big : big).toString().replace(/\B(?=(\d{3})+(?!\d))/g, ",");
    return neg ? "(" + s + ")" : s; // 負數用括號，不用紅字
  }
  function pad(n, w) {
    return String(n).padStart(w, "0");
  }
  function todayIso() {
    var d = new Date();
    return d.getFullYear() + "-" + pad(d.getMonth() + 1, 2) + "-" + pad(d.getDate(), 2);
  }
  function roc(iso) {
    var p = iso.split("-");
    return Number(p[0]) - 1911 + "/" + p[1] + "/" + p[2];
  }
  function rocMonth(ym) {
    return Number(ym.slice(0, 4)) - 1911 + " 年 " + Number(ym.slice(5, 7)) + " 月";
  }

  // ---------- state ----------
  var records = []; // {docNo, entryNo, date, kind, label, debit, credit, type, amount(BigInt), memo, method, voided}
  var form = { kind: "expense", cat: 7, method: "cash", digits: "1280" };
  var reportMonth = null;

  function nextNumbers(date) {
    var ym = date.slice(0, 4) + date.slice(5, 7);
    var seq = 1;
    records.forEach(function (r) {
      if (r.entryNo.slice(0, 6) === ym) seq = Math.max(seq, Number(r.entryNo.slice(6)) + 1);
    });
    return { docNo: "Q" + ym + pad(seq, 4), entryNo: ym + pad(seq, 4) };
  }

  function add(kind, catIndex, method, digits, date, memo, sample) {
    var p = posting(kind, catIndex, method);
    var n = nextNumbers(date);
    records.push({
      docNo: n.docNo, entryNo: n.entryNo, date: date, kind: kind, label: p.label, debit: p.debit, credit: p.credit,
      type: p.type, amount: BigInt(digits), memo: memo || p.label, method: method, voided: false, sample: !!sample,
    });
  }

  // Sample rows are for looking around only: they do not use up the 20-entry allowance.
  function ownCount() {
    return records.filter(function (r) { return !r.sample; }).length;
  }
  var keepSamples = false; // the visitor chose to record on top of the samples

  // ---------- 記一筆 ----------
  var catsEl = document.getElementById("cats");
  var methodsEl = document.getElementById("methods");
  var dateEl = document.getElementById("date");
  var memoEl = document.getElementById("memo");
  var msgEl = document.getElementById("msg");
  var saveEl = document.getElementById("save");
  dateEl.value = roc(todayIso());

  // 民國日期 115/12/05 → 2026-12-05, or null when it is not a real date.
  function parseRoc(text) {
    var m = /^(\d{2,3})[\/.-](\d{1,2})[\/.-](\d{1,2})$/.exec(text.trim());
    if (!m) return null;
    var y = Number(m[1]) + 1911, mo = Number(m[2]), d = Number(m[3]);
    var dt = new Date(y, mo - 1, d);
    if (dt.getFullYear() !== y || dt.getMonth() !== mo - 1 || dt.getDate() !== d) return null;
    return y + "-" + pad(mo, 2) + "-" + pad(d, 2);
  }

  function chip(text, pressed, onClick) {
    var b = el("button", null, text);
    b.type = "button";
    b.setAttribute("aria-pressed", String(pressed));
    b.addEventListener("click", onClick);
    return b;
  }

  function renderEntry() {
    app.querySelectorAll(".seg button").forEach(function (b) {
      b.setAttribute("aria-pressed", String(b.dataset.kind === form.kind));
    });
    catsEl.replaceChildren.apply(catsEl, CATS[form.kind].map(function (c, i) {
      return chip(c[0], i === form.cat, function () { form.cat = i; renderEntry(); });
    }));
    methodsEl.replaceChildren.apply(methodsEl, METHODS.map(function (m) {
      return chip(m[1], m[0] === form.method, function () { form.method = m[0]; renderEntry(); });
    }));
    var p = posting(form.kind, form.cat, form.method);
    var text = form.digits ? fmt(BigInt(form.digits)) : "0";
    document.getElementById("amount").textContent = text;
    document.getElementById("debit").textContent = p.debit;
    document.getElementById("credit").textContent = p.credit;
    document.getElementById("vtype").textContent = p.type;
    document.getElementById("dAmt").textContent = text;
    document.getElementById("cAmt").textContent = text;
    var own = ownCount();
    var samples = records.length - own;
    var full = own >= LIMIT;
    saveEl.disabled = full;
    document.getElementById("trial").textContent = "已記 " + own + "／" + LIMIT + " 筆" + (samples ? "（另有 " + samples + " 筆範例）" : "");
    document.getElementById("trial").classList.toggle("full", full);
    if (full) msgEl.textContent = "已記滿 20 筆，和試用版一樣不能再新增。正式程式匯入授權檔後就能繼續記帳，資料原樣保留。";
  }

  app.querySelectorAll(".seg button").forEach(function (b) {
    b.addEventListener("click", function () {
      form.kind = b.dataset.kind;
      form.cat = 0;
      renderEntry();
    });
  });

  function press(k) {
    if (k === "⌫") form.digits = form.digits.slice(0, -1);
    else form.digits = (form.digits + k).replace(/^0+/, "").slice(0, 9);
    renderEntry();
  }
  var keysEl = document.getElementById("keys");
  ["1", "2", "3", "4", "5", "6", "7", "8", "9", "00", "0", "⌫"].forEach(function (k) {
    var b = el("button", null, k);
    b.type = "button";
    b.setAttribute("aria-label", k === "⌫" ? "刪除一位" : "輸入 " + k);
    b.addEventListener("click", function () { press(k); });
    keysEl.appendChild(b);
  });
  // Typing digits works while the keypad area has focus (not inside the date or memo fields).
  document.getElementById("pad").addEventListener("keydown", function (e) {
    if (/^[0-9]$/.test(e.key)) press(e.key);
    else if (e.key === "Backspace") press("⌫");
    else return;
    e.preventDefault();
  });

  saveEl.addEventListener("click", function () {
    if (ownCount() >= LIMIT) return;
    if (!form.digits || BigInt(form.digits) === 0n) {
      msgEl.textContent = "請輸入金額，金額必須大於 0。";
      return;
    }
    var iso = parseRoc(dateEl.value);
    if (!iso) {
      msgEl.textContent = "日期格式不正確，請用民國年，例如 115/12/05。";
      dateEl.focus();
      return;
    }
    if (!keepSamples && records.some(function (r) { return r.sample; })) {
      askAboutSamples(function () { saveEl.click(); });
      return;
    }
    add(form.kind, form.cat, form.method, form.digits, iso, memoEl.value.trim());
    var r = records[records.length - 1];
    msgEl.textContent = "已記下 " + r.label + " NT$ " + fmt(r.amount) + "，產生傳票 " + r.entryNo + "。";
    reportMonth = r.date.slice(0, 7);
    form.digits = "";
    memoEl.value = "";
    renderAll();
  });

  // First own entry while samples are loaded: clear them, or keep them and count both.
  function askAboutSamples(then) {
    var box = el("div", "ask");
    box.setAttribute("role", "group");
    box.setAttribute("aria-label", "範例資料仍在");
    box.appendChild(el("p", null, "範例資料仍在。要先清除範例，只留下你自己記的嗎？"));
    var clear = el("button", "btn btn-primary", "清除範例");
    var keep = el("button", "btn btn-secondary", "保留一起算");
    clear.type = keep.type = "button";
    clear.addEventListener("click", function () {
      removeSamples();
      msgEl.textContent = "";
      then();
    });
    keep.addEventListener("click", function () {
      keepSamples = true;
      msgEl.textContent = "";
      then();
    });
    var row = el("div", "ask-actions");
    row.appendChild(clear);
    row.appendChild(keep);
    box.appendChild(row);
    msgEl.replaceChildren(box);
    clear.focus();
  }

  function removeSamples() {
    records = records.filter(function (r) { return !r.sample; });
    keepSamples = false;
    renumber();
  }

  // ---------- 紀錄 ----------
  function renderList() {
    document.getElementById("clear-sample").hidden = !records.some(function (r) { return r.sample; });
    var box = document.getElementById("list");
    if (!records.length) {
      box.replaceChildren(el("p", "note", "還沒有紀錄。到「記一筆」記一筆，或按「載入範例資料」。"));
      return;
    }
    var table = el("table", "tbl");
    table.setAttribute("aria-label", "收支紀錄");
    table.innerHTML = "<thead><tr><th scope=\"col\">日期</th><th scope=\"col\">單號</th><th scope=\"col\">類別</th><th scope=\"col\">摘要</th><th scope=\"col\" class=\"r\">金額</th><th scope=\"col\"><span class=\"visually-hidden\">操作</span></th></tr></thead>";
    var body = el("tbody");
    byNumberDesc().forEach(function (r) {
      var tr = el("tr", r.voided ? "void" : null);
      tr.appendChild(el("td", null, roc(r.date)));
      var no = el("td", "mono", r.docNo);
      if (r.sample) no.appendChild(el("span", "badge sample", "範例"));
      tr.appendChild(no);
      tr.appendChild(el("td", null, (r.kind === "income" ? "收入・" : "支出・") + r.label));
      tr.appendChild(el("td", null, r.memo));
      tr.appendChild(el("td", "r num", fmt(r.amount)));
      var td = el("td", "r");
      if (r.voided) td.appendChild(el("span", "badge", "已作廢"));
      else {
        var b = el("button", "btn btn-link", "作廢");
        b.type = "button";
        b.setAttribute("aria-label", "作廢 " + r.docNo);
        b.addEventListener("click", function () {
          r.voided = true;
          renderAll();
        });
        td.appendChild(b);
      }
      tr.appendChild(td);
      body.appendChild(tr);
    });
    table.appendChild(body);
    box.replaceChildren(
      table,
      el("p", "note", "已過帳的紀錄不能刪除，只能作廢（保留單號、不計入報表），作廢的也算在 20 筆裡，和正式程式相同。範例資料不佔 20 筆。"),
    );
  }

  document.getElementById("sample-top").addEventListener("click", function () {
    loadSample();
    select(document.getElementById("tab-list"));
    app.scrollIntoView({ behavior: matchMedia("(prefers-reduced-motion: reduce)").matches ? "auto" : "smooth", block: "start" });
    document.getElementById("tab-list").focus({ preventScroll: true });
  });
  document.getElementById("sample").addEventListener("click", loadSample);

  function byNumberDesc() {
    return records.slice().sort(function (a, b) { return a.entryNo < b.entryNo ? 1 : a.entryNo > b.entryNo ? -1 : 0; });
  }

  // Replaces earlier samples; the visitor's own entries stay.
  function loadSample() {
    var d = new Date();
    var ym = d.getFullYear() + "-" + pad(d.getMonth() + 1, 2) + "-";
    var day = function (n) { return ym + pad(Math.min(n, d.getDate()), 2); };
    records = records.filter(function (r) { return !r.sample; });
    keepSamples = false;
    var sample = [
      ["income", 0, "cash", "18600", 1, "門市咖啡豆銷售"],
      ["expense", 1, "bank", "25000", 1, "店面租金"],
      ["expense", 0, "bank", "32400", 2, "生豆進貨"],
      ["income", 1, "bank", "12000", 3, "烘豆代工"],
      ["income", 0, "card", "9800", 5, "網路訂單刷卡"],
      ["expense", 2, "bank", "4380", 6, "電費"],
      ["expense", 7, "cash", "620", 6, "包裝標籤"],
      ["income", 0, "cash", "31350", 8, "門市咖啡豆銷售"],
      ["income", 0, "bank", "16800", 11, "企業禮盒訂單"],
      ["expense", 4, "cash", "1260", 9, "宅配運費"],
      ["expense", 6, "card", "2100", 10, "客戶餐敘"],
      ["income", 2, "bank", "35", 12, "活存利息"],
    ];
    sample.forEach(function (s) { add(s[0], s[1], s[2], s[3], day(s[4]), s[5], true); });
    renumber();
    reportMonth = ym.slice(0, 7);
    msgEl.textContent = "";
    renderAll();
    document.getElementById("list").prepend(el("p", "note", "已載入咖啡工作室本月的 " + sample.length + " 筆範例，不佔 20 筆額度。到「傳票」「損益表」看看結果；不需要時按「清除範例」。"));
  }

  // Numbers follow date order within each month, like posting in date order.
  function renumber() {
    var seq = {};
    records.sort(function (a, b) { return a.date < b.date ? -1 : a.date > b.date ? 1 : 0; }); // stable
    records.forEach(function (r) {
      var key = r.date.slice(0, 4) + r.date.slice(5, 7);
      seq[key] = (seq[key] || 0) + 1;
      r.entryNo = key + pad(seq[key], 4);
      r.docNo = "Q" + r.entryNo;
    });
  }

  document.getElementById("clear-sample").addEventListener("click", function () {
    removeSamples();
    renderAll();
  });

  document.getElementById("clear").addEventListener("click", function () {
    keepSamples = false;
    records = [];
    reportMonth = null;
    msgEl.textContent = "";
    renderAll();
  });

  // ---------- 傳票 ----------
  function renderJournal() {
    var box = document.getElementById("journal");
    if (!records.length) {
      box.replaceChildren(el("p", "note", "還沒有傳票。"));
      return;
    }
    var list = el("div", "vouchers");
    byNumberDesc().forEach(function (r) {
      var v = el("article", "voucher" + (r.voided ? " void" : ""));
      v.setAttribute("aria-label", "傳票 " + r.entryNo);
      var head = el("div", "vhead");
      head.appendChild(el("b", "mono", r.entryNo));
      head.appendChild(el("span", null, r.type));
      head.appendChild(el("span", null, roc(r.date)));
      head.appendChild(el("span", "badge" + (r.voided ? "" : " ok"), r.voided ? "已作廢" : "已過帳"));
      v.appendChild(head);
      var t = el("table", "tbl vt");
      t.innerHTML = "<thead><tr><th scope=\"col\">科目</th><th scope=\"col\">摘要</th><th scope=\"col\" class=\"r\">借方</th><th scope=\"col\" class=\"r\">貸方</th></tr></thead>";
      var b = el("tbody");
      [[r.debit, fmt(r.amount), ""], [r.credit, "", fmt(r.amount)]].forEach(function (l, i) {
        var tr = el("tr");
        tr.appendChild(el("td", i ? "indent" : null, l[0]));
        tr.appendChild(el("td", null, r.memo));
        tr.appendChild(el("td", "r num", l[1]));
        tr.appendChild(el("td", "r num", l[2]));
        b.appendChild(tr);
      });
      var tot = el("tr", "total");
      tot.appendChild(el("td", null, "合計"));
      tot.appendChild(el("td", null, "借貸平衡"));
      tot.appendChild(el("td", "r num", fmt(r.amount)));
      tot.appendChild(el("td", "r num", fmt(r.amount)));
      b.appendChild(tot);
      t.appendChild(b);
      v.appendChild(t);
      v.appendChild(el("p", "vfoot", "來源：收支記帳 " + r.docNo));
      list.appendChild(v);
    });
    box.replaceChildren(list);
  }

  // ---------- 損益表 ----------
  function renderReport() {
    var box = document.getElementById("report");
    var live = records.filter(function (r) { return !r.voided; });
    var months = [];
    live.forEach(function (r) {
      var m = r.date.slice(0, 7);
      if (months.indexOf(m) < 0) months.push(m);
    });
    months.sort().reverse();
    if (!months.length) {
      box.replaceChildren(el("p", "note", "還沒有可計算的紀錄。記幾筆或載入範例資料後，這裡會出現本月損益表。"));
      return;
    }
    if (!reportMonth || months.indexOf(reportMonth) < 0) reportMonth = months[0];

    var pick = el("label", "month");
    pick.appendChild(document.createTextNode("期間 "));
    var sel = el("select");
    months.forEach(function (m) {
      var o = el("option", null, rocMonth(m));
      o.value = m;
      o.selected = m === reportMonth;
      sel.appendChild(o);
    });
    sel.addEventListener("change", function () {
      reportMonth = sel.value;
      renderReport();
      document.querySelector("#report select").focus();
    });
    pick.appendChild(sel);

    var rows = live.filter(function (r) { return r.date.slice(0, 7) === reportMonth; });
    function group(kind) {
      var map = {};
      rows.filter(function (r) { return r.kind === kind; }).forEach(function (r) {
        var acct = kind === "income" ? r.credit : r.debit;
        map[acct] = (map[acct] || 0n) + r.amount;
      });
      return Object.keys(map).map(function (k) { return [k, map[k]]; }).sort(function (a, b) { return a[1] > b[1] ? -1 : a[1] < b[1] ? 1 : 0; });
    }
    var inc = group("income");
    var exp = group("expense");
    var sum = function (g) { return g.reduce(function (s, x) { return s + x[1]; }, 0n); };
    var ti = sum(inc), te = sum(exp), net = ti - te;

    var t = el("table", "tbl pl");
    t.setAttribute("aria-label", "綜合損益表 " + rocMonth(reportMonth));
    var b = el("tbody");
    function row(name, amt, cls) {
      var tr = el("tr", cls || null);
      tr.appendChild(el(cls === "sec" ? "th" : "td", cls === "item" ? "indent" : null, name));
      tr.appendChild(el("td", "r num", amt === null ? "" : fmt(amt)));
      b.appendChild(tr);
    }
    row("收入", null, "sec");
    inc.forEach(function (x) { row(x[0], x[1], "item"); });
    row("收入合計", ti, "sub");
    row("費用", null, "sec");
    exp.forEach(function (x) { row(x[0], x[1], "item"); });
    row("費用合計", te, "sub");
    row(net < 0n ? "本期淨損" : "本期淨利", net, "total");
    t.appendChild(b);

    var chart = el("div", "share");
    chart.appendChild(el("h3", null, "費用結構"));
    if (!exp.length) chart.appendChild(el("p", "note", "這個月沒有費用。"));
    exp.forEach(function (x) {
      var line = el("div", "share-row");
      line.appendChild(el("span", "share-name", x[0]));
      var track = el("span", "share-track");
      var fill = el("i");
      // Percent for drawing only; the amounts shown are exact.
      fill.style.width = Number((x[1] * 1000n) / (te || 1n)) / 10 + "%";
      track.appendChild(fill);
      line.appendChild(track);
      line.appendChild(el("span", "share-amt num", fmt(x[1])));
      chart.appendChild(line);
    });

    var grid = el("div", "report-grid");
    var left = el("div");
    left.appendChild(el("h3", null, "綜合損益表"));
    left.appendChild(el("p", "note", "期間 " + rocMonth(reportMonth) + "　單位：新臺幣元，作廢不計"));
    left.appendChild(t);
    grid.appendChild(left);
    grid.appendChild(chart);
    box.replaceChildren(pick, grid);
  }

  // ---------- tabs ----------
  var tabs = Array.prototype.slice.call(app.querySelectorAll('[role="tab"]'));
  function select(tab) {
    tabs.forEach(function (t) {
      var on = t === tab;
      t.setAttribute("aria-selected", String(on));
      t.tabIndex = on ? 0 : -1;
      document.getElementById(t.getAttribute("aria-controls")).hidden = !on;
    });
  }
  tabs.forEach(function (t, i) {
    t.addEventListener("click", function () { select(t); });
    t.addEventListener("keydown", function (e) {
      var step = e.key === "ArrowRight" ? 1 : e.key === "ArrowLeft" ? -1 : 0;
      if (!step) return;
      e.preventDefault();
      var next = tabs[(i + step + tabs.length) % tabs.length];
      select(next);
      next.focus();
    });
  });

  function renderAll() {
    renderEntry();
    renderList();
    renderJournal();
    renderReport();
  }
  renderAll();
})();
