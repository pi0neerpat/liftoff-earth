(() => {
  const AGENTS = {
    claude: "claude/index.html",
    gpt: "gpt/index.html",
    gemini: "gemini/index.html",
  };

  const tabs = Array.from(document.querySelectorAll(".shell-tab"));
  const vpBtns = Array.from(document.querySelectorAll(".vp-btn"));
  const singlePane = document.getElementById("single-pane");
  const agentFrame = document.getElementById("agent-frame");
  const compareGrid = document.getElementById("compare-grid");
  const standaloneLink = document.getElementById("standalone-link");

  let compareLoaded = false;

  function setAgent(key, pushHash = true) {
    const valid = key === "compare" || Boolean(AGENTS[key]);
    const target = valid ? key : "gpt";

    tabs.forEach((btn) => {
      const active = btn.dataset.agent === target;
      btn.classList.toggle("is-active", active);
      btn.setAttribute("aria-selected", String(active));
    });

    if (target === "compare") {
      singlePane.hidden = true;
      compareGrid.hidden = false;
      standaloneLink.hidden = true;
      if (!compareLoaded) {
        compareGrid.querySelectorAll("iframe[data-src]").forEach((frame) => {
          frame.src = frame.dataset.src;
        });
        compareLoaded = true;
      }
    } else {
      compareGrid.hidden = true;
      singlePane.hidden = false;
      standaloneLink.hidden = false;
      const url = AGENTS[target];
      if (!agentFrame.getAttribute("src") || !agentFrame.getAttribute("src").endsWith(url)) {
        agentFrame.src = url;
      }
      standaloneLink.href = url;
    }

    if (pushHash && window.location.hash !== `#${target}`) {
      window.history.replaceState(null, "", `#${target}`);
    }
  }

  tabs.forEach((btn) => {
    btn.addEventListener("click", () => setAgent(btn.dataset.agent));
  });

  vpBtns.forEach((btn) => {
    btn.addEventListener("click", () => {
      vpBtns.forEach((b) => b.classList.toggle("is-active", b === btn));
      agentFrame.style.width = btn.dataset.width;
    });
  });

  window.addEventListener("hashchange", () => {
    setAgent(window.location.hash.replace(/^#/, ""), false);
  });

  const initial = window.location.hash.replace(/^#/, "") || "gpt";
  setAgent(initial, false);
})();
