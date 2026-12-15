// 小帳房官網: the 6-month chart in the mock screen and the in-browser quick-entry card.
// Nothing is sent anywhere; amounts are whole NT dollars kept as digit strings.
(function () {
  "use strict";

  var trend = [["7月", 62, 44], ["8月", 70, 52], ["9月", 58, 49], ["10月", 80, 47], ["11月", 74, 60], ["12月", 92, 48]];
  var bars = document.getElementById("bars");
  if (bars) {
    trend.forEach(function (m) {
      var col = document.createElement("div");
      col.className = "col";
      var pair = document.createElement("div");
      pair.className = "pair";
      [["inc", m[1]], ["exp", m[2]]].forEach(function (b) {
        var bar = document.createElement("i");
        bar.className = b[0];
        bar.style.height = b[1] + "%"; // CSSOM, allowed by the CSP (no inline style attributes)
        pair.appendChild(bar);
      });
      var label = document.createElement("span");
      label.textContent = m[0];
      col.appendChild(pair);
      col.appendChild(label);
      bars.appendChild(col);
    });
  }

  // Same categories and accounts as the program (Core.Accounting.QuickEntryRules).
  var CATS = {
    income: [["銷貨收入", "銷貨收入"], ["勞務收入", "勞務收入"], ["利息收入", "利息收入"], ["其他收入", "其他收入"]],
    expense: [["文具用品", "文具用品"], ["交通", "旅費"], ["店面租金", "租金支出"], ["水電瓦斯", "水電瓦斯費"], ["餐敘", "交際費"], ["進貨", "進貨"]],
  };
  var state = { kind: "expense", cat: 0, digits: "1280" };
  var card = document.getElementById("quick");
  if (!card) return;
  var catsEl = document.getElementById("cats");
  var keysEl = document.getElementById("keys");

  function fmt(d) {
    return (d || "0").replace(/\B(?=(\d{3})+(?!\d))/g, ",");
  }

  function render() {
    card.querySelectorAll(".seg button").forEach(function (b) {
      b.setAttribute("aria-pressed", String(b.dataset.kind === state.kind));
    });
    catsEl.innerHTML = "";
    CATS[state.kind].forEach(function (c, i) {
      var b = document.createElement("button");
      b.type = "button";
      b.textContent = c[0];
      b.setAttribute("aria-pressed", String(i === state.cat));
      b.addEventListener("click", function () {
        state.cat = i;
        render();
      });
      catsEl.appendChild(b);
    });
    var cat = CATS[state.kind][state.cat];
    var cash = state.kind === "expense" && cat[0] === "店面租金" ? "銀行存款" : "現金";
    var debit = state.kind === "expense" ? cat[1] : cash;
    var credit = state.kind === "expense" ? cash : cat[1];
    var text = fmt(state.digits);
    document.getElementById("amount").textContent = text;
    document.getElementById("debit").textContent = debit;
    document.getElementById("credit").textContent = credit;
    document.getElementById("dAmt").textContent = text;
    document.getElementById("cAmt").textContent = text;
  }

  card.querySelectorAll(".seg button").forEach(function (b) {
    b.addEventListener("click", function () {
      state.kind = b.dataset.kind;
      state.cat = 0;
      render();
    });
  });

  function press(k) {
    if (k === "⌫") state.digits = state.digits.slice(0, -1);
    else state.digits = (state.digits + k).replace(/^0+/, "").slice(0, 9);
    render();
  }
  ["1", "2", "3", "4", "5", "6", "7", "8", "9", "00", "0", "⌫"].forEach(function (k) {
    var b = document.createElement("button");
    b.type = "button";
    b.textContent = k;
    b.setAttribute("aria-label", k === "⌫" ? "刪除一位" : "輸入 " + k);
    b.addEventListener("click", function () {
      press(k);
    });
    keysEl.appendChild(b);
  });
  // Typing digits works too while the card has focus.
  card.addEventListener("keydown", function (e) {
    if (/^[0-9]$/.test(e.key)) press(e.key);
    else if (e.key === "Backspace") press("⌫");
    else return;
    e.preventDefault();
  });

  render();
})();
