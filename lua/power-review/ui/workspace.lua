local M = {}
local config = require("power-review.config")
local cli = require("power-review.cli")

function M.error(err)
  vim.notify("[PowerReview] " .. tostring(err), vim.log.levels.ERROR)
end

function M.run(args, cb, opts)
  cli.run_async(args, function(err, data)
    if err then
      M.error(err)
    else
      cb(data)
    end
  end, opts)
end

function M.select(title, items, label, choose)
  if #items == 0 then
    vim.notify("[PowerReview] " .. title .. ": no results")
    return
  end
  local provider = config.get().ui.pickers.provider
  local function clean(item)
    return (label(item):gsub("[\r\n]", " "))
  end
  local function accept(item)
    if item then
      choose(item)
    end
  end
  if provider == "snacks" and pcall(require, "snacks") then
    local rows = {}
    for _, item in ipairs(items) do
      table.insert(rows, { text = clean(item), entry = item })
    end
    require("snacks").picker({
      title = title,
      items = rows,
      format = "text",
      confirm = function(picker, item)
        picker:close()
        accept(item and item.entry)
      end,
    })
  elseif provider == "mini.pick" and pcall(require, "mini.pick") then
    local rows = {}
    for _, item in ipairs(items) do
      table.insert(rows, { text = clean(item), entry = item })
    end
    require("mini.pick").start({
      source = {
        name = title,
        items = rows,
        choose = function(item)
          vim.schedule(function()
            accept(item.entry)
          end)
        end,
      },
    })
  else
    vim.ui.select(items, { prompt = title, format_item = clean }, accept)
  end
end

function M.panel(title, content, ft, reuse)
  local buf = reuse
  if not buf or not vim.api.nvim_buf_is_valid(buf) then
    vim.cmd("botright 16new")
    buf = vim.api.nvim_get_current_buf()
    vim.bo[buf].buftype = "nofile"
    vim.bo[buf].bufhidden = "wipe"
    vim.bo[buf].swapfile = false
    vim.bo[buf].filetype = ft or "markdown"
    vim.wo.cursorline = true
    vim.wo.wrap = true
    vim.api.nvim_buf_set_name(buf, ("powerreview://%d/%s"):format(buf, title))
    vim.keymap.set("n", "q", "<cmd>close<cr>", { buffer = buf, silent = true })
    if not ft or ft == "markdown" then
      pcall(vim.treesitter.start, buf, "markdown")
    end
  end
  vim.bo[buf].modifiable = true
  vim.api.nvim_buf_set_lines(buf, 0, -1, false, vim.split(content:gsub("\r\n", "\n"), "\n", { plain = true }))
  vim.bo[buf].modifiable = false
  return buf
end

local function inbox_args(cmd)
  local cfg = config.get().inbox
  if cfg.org then
    vim.list_extend(cmd, { "--org", cfg.org })
  end
  if cfg.project then
    vim.list_extend(cmd, { "--project", cfg.project })
  end
  return cmd
end

local function acknowledge(id, cb)
  if not id then
    return
  end
  M.run({ "events", "--ack", tostring(id) }, function()
    cb()
  end)
end

local function explain(item)
  local lines = { "# " .. item.title, item.url, "", "## Why this PR?" }
  for _, reason in ipairs(item.evidence or {}) do
    local match = { "- " .. reason.kind }
    if reason.topic or reason.rule then
      table.insert(match, reason.topic or reason.rule)
    end
    if reason.location then
      table.insert(match, reason.location)
    end
    if reason.file then
      table.insert(match, reason.file .. (reason.line and ":" .. reason.line or ""))
    end
    if reason.thread_id then
      table.insert(match, ("thread #%d comment #%d"):format(reason.thread_id, reason.comment_id))
    end
    table.insert(lines, table.concat(match, " · "))
  end
  table.insert(lines, "\n## " .. item.state .. "\n" .. item.state_reason)
  table.insert(lines, "Checkout: " .. item.availability .. "  " .. (item.repo_path or ""))
  table.insert(lines, "Observed: " .. item.observed_at .. (item.stale and " (stale)" or ""))
  table.insert(lines, "Discussion checked: " .. (item.activity_checked_at or "not checked"))
  for _, mention in ipairs(item.mentions or {}) do
    table.insert(lines, mention.url)
  end
  M.panel("Discovery evidence", table.concat(lines, "\n"))
end

function M.mentions(unread)
  local buf
  local function refresh(cached)
    local cmd = inbox_args({ "mentions", "--refresh", cached and "cached" or "deep" })
    if unread then
      table.insert(cmd, "--unread")
    end
    M.run(cmd, function(data)
      local lines, rows = { "Mentions | <CR> discussion   a acknowledge   R refresh   q close", "" }, {}
      for _, item in ipairs(data.items) do
        for _, mention in ipairs(item.mentions) do
          if not unread or not mention.acknowledged then
            table.insert(rows, mention)
            table.insert(
              lines,
              ("%s %s #%d · %s · thread #%d%s"):format(
                mention.acknowledged and " " or "*",
                item.repository,
                item.id,
                mention.author,
                mention.thread_id,
                item.stale and " · stale" or ""
              )
            )
          end
        end
      end
      if #rows == 0 then
        table.insert(lines, "No matching mentions")
      end
      vim.list_extend(lines, data.warnings or {})
      buf = M.panel("Mentions", table.concat(lines, "\n"), "power-review-mentions", buf)
      vim.keymap.set("n", "<CR>", function()
        local row = rows[vim.fn.line(".") - 2]
        if row then
          vim.ui.open(row.url)
        end
      end, { buffer = buf })
      vim.keymap.set("n", "a", function()
        local row = rows[vim.fn.line(".") - 2]
        if row then
          acknowledge(row.event_id, function()
            refresh(true)
          end)
        end
      end, { buffer = buf })
      vim.keymap.set("n", "R", function()
        refresh(false)
      end, { buffer = buf })
    end, { timeout = 120000 })
  end
  refresh(false)
end

function M.events()
  M.run({ "events", "--unacknowledged" }, function(result)
    M.select("Unread discovery events", result.events, function(evt)
      return ("#%d %s  %s"):format(evt.id, evt.type, evt.url)
    end, function(evt)
      M.select("Event #" .. evt.id, { "Open", "Acknowledge" }, tostring, function(action)
        if action == "Open" then
          vim.ui.open(evt.url .. (evt.thread_id and "?discussionId=" .. evt.thread_id or ""))
        else
          acknowledge(evt.id, M.events)
        end
      end)
    end)
  end)
end

function M.inbox(args)
  local cfg = config.get().inbox
  local command = inbox_args({ "inbox" })
  local requested = args[2]
  local depth = vim.tbl_contains({ "cached", "fast", "deep", "adaptive" }, requested) and requested or nil
  if cfg.checks then
    table.insert(command, "--checks")
  end
  for name, value in pairs({
    scope = (not depth and requested) or cfg.scope,
    search = args[3],
    state = cfg.state,
    sort = cfg.sort,
  }) do
    vim.list_extend(command, { "--" .. name, value })
  end
  local buf = M.panel("Inbox", "Loading pull requests…", "power-review-inbox")
  local loading, shown = false, nil
  local function load(refresh, warming)
    if loading or not vim.api.nvim_buf_is_valid(buf) then
      return
    end
    loading = true
    local cmd = vim.deepcopy(command)
    local mode = refresh or depth or cfg.refresh
    if mode then
      vim.list_extend(cmd, { "--refresh", mode })
    end
    cli.run_async(cmd, function(err, data)
      loading = false
      if not vim.api.nvim_buf_is_valid(buf) then
        return
      end
      if err then
        if warming then
          return load()
        end
        if shown then
          vim.bo[buf].modifiable = true
          vim.api.nvim_buf_set_lines(
            buf,
            1,
            2,
            false,
            { "Refresh failed · showing cached rows · " .. err:gsub("[\r\n]", " ") }
          )
          vim.bo[buf].modifiable = false
        else
          M.panel("Inbox", err, nil, buf)
        end
        return
      end
      local win = vim.fn.bufwinid(buf)
      local selected = win > 0 and shown and shown[vim.api.nvim_win_get_cursor(win)[1] - 2]
      local lines = {
        "PowerReview | <CR> open   i why   R refresh   D deep   C cache   / search   q close",
        (warming and "Cached · refreshing" or data.refresh or mode or "fast")
          .. " · "
          .. (data.last_refresh or "never refreshed")
          .. (
            (data.reused_activity or 0) > 0
              and (" · %d discussion checks reused, %d overdue"):format(
                data.reused_activity,
                data.budget_deferred or 0
              )
            or ""
          ),
      }
      for _, item in ipairs(data.items) do
        table.insert(
          lines,
          ("[%s] %s/%s #%d  %s  · %s%s%s"):format(
            table.concat(item.reasons, ", "),
            item.project,
            item.repository,
            item.id,
            item.title:gsub("[\r\n]", " "),
            item.author,
            item.draft and " [draft]" or "",
            " · " .. item.state .. (item.stale and " · stale" or "") .. (item.build and " · " .. item.build or "")
          )
        )
      end
      if #data.items == 0 then
        table.insert(lines, "No matching reviews")
      end
      for _, message in ipairs(data.warnings or {}) do
        table.insert(lines, "Warning: " .. message)
      end
      -- Keep the selected PR and avoid replacing unchanged rows during polling.
      local old = vim.api.nvim_buf_get_lines(buf, 0, -1, false)
      vim.bo[buf].modifiable = true
      for i, text in ipairs(lines) do
        text = text:gsub("[\r\n]", " ")
        if old[i] ~= text then
          vim.api.nvim_buf_set_lines(buf, i - 1, i, false, { text })
        end
      end
      if #old > #lines then
        vim.api.nvim_buf_set_lines(buf, #lines, -1, false, {})
      end
      vim.bo[buf].modifiable = false
      shown = data.items
      if selected then
        for i, item in ipairs(shown) do
          if item.url == selected.url then
            vim.api.nvim_win_set_cursor(win, { i + 2, 0 })
          end
        end
      end
      vim.keymap.set("n", "i", function()
        local item = data.items[vim.fn.line(".") - 2]
        if item then
          explain(item)
        end
      end, { buffer = buf })
      vim.keymap.set("n", "<CR>", function()
        local pr = data.items[vim.fn.line(".") - 2]
        if not pr then
          return
        end
        require("power-review.review").start_review(pr.url, function(failure)
          if failure then
            M.error(failure)
          else
            vim.cmd("PowerReview dashboard")
          end
        end)
      end, { buffer = buf })
      if warming then
        load()
      end
    end, { timeout = 120000, background = true })
  end
  vim.keymap.set("n", "R", load, { buffer = buf })
  vim.keymap.set("n", "D", function()
    load("deep")
  end, { buffer = buf })
  vim.keymap.set("n", "C", function()
    load("cached")
  end, { buffer = buf })
  if cfg.cache_first and (depth or cfg.refresh) ~= "cached" then
    load("cached", true)
  else
    load()
  end
  if (cfg.refresh_seconds or 0) > 0 then
    local timer = vim.uv.new_timer()
    local ms = math.max(30, cfg.refresh_seconds) * 1000
    timer:start(ms, ms, vim.schedule_wrap(load))
    vim.api.nvim_create_autocmd("BufWipeout", {
      once = true,
      buffer = buf,
      callback = function()
        timer:stop()
        timer:close()
      end,
    })
  end
end

function M.manage(session, args)
  if args[2] == "create" then
    if not args[8] then
      return M.error("pr create <org> <project> <repo> <source> <target> <title>")
    end
    return M.run({
      "pr",
      "create",
      "--org",
      args[3],
      "--project",
      args[4],
      "--repo",
      args[5],
      "--source",
      args[6],
      "--target",
      args[7],
      "--title",
      table.concat(args, " ", 8),
      "--draft",
    }, function(result)
      vim.notify("Draft PR created: " .. result.url)
    end)
  end
  if not session or session.local_review then
    return M.error("Open a hosted PR, or use pr create")
  end
  local function send(action, value)
    local cmd = { "pr", action, "--pr-url", session.pr_url }
    if action == "complete" or action == "auto-complete" then
      vim.list_extend(cmd, { "--strategy", value or "noFastForward" })
    elseif value then
      vim.list_extend(cmd, { "--value", value })
    end
    vim.ui.input(
      { prompt = ("Apply %s %s to PR #%d? (y/n) "):format(action, value or "", session.pr_id) },
      function(answer)
        if answer ~= "y" or (require("power-review").get_current_session() or {}).id ~= session.id then
          return
        end
        M.run(cmd, function()
          require("power-review.review").refresh_session(function(err)
            if err then
              M.error(err)
            else
              vim.notify("Updated PR #" .. session.pr_id)
            end
          end)
        end)
      end
    )
  end
  local function choose(action)
    if args[3] then
      return send(action, table.concat(args, " ", 3))
    end
    if action == "complete" or action == "auto-complete" then
      M.select("Merge strategy", { "noFastForward", "squash", "rebase", "rebaseMerge" }, tostring, function(strategy)
        send(action, strategy)
      end)
    elseif vim.tbl_contains({ "draft", "publish", "cancel-auto-complete", "abandon", "reactivate" }, action) then
      send(action)
    else
      vim.ui.input({ prompt = action .. " value: " }, function(value)
        if value and value ~= "" then
          send(action, value)
        end
      end)
    end
  end
  if args[2] then
    return choose(args[2])
  end
  M.select("Manage PR #" .. session.pr_id, {
    "title",
    "draft",
    "publish",
    "add-reviewer",
    "require-reviewer",
    "remove-reviewer",
    "add-label",
    "remove-label",
    "link",
    "unlink",
    "retarget",
    "auto-complete",
    "cancel-auto-complete",
    "complete",
    "abandon",
    "reactivate",
  }, tostring, choose)
end

function M.proposals(session)
  local url = session.pr_url
  local buf
  local function render()
    M.run({ "proposal", "list", "--pr-url", url }, function(data)
      local lines = {
        "Proposed fixes | <CR> diff   a approve   r reject   p apply   P apply + push   t test   e edit",
        "R request revision   u update pin   s select file/hunks   c thread   C continue   X abort   g refresh   q close",
      }
      for _, entry in ipairs(data.proposals) do
        local p = entry.proposal
        table.insert(
          lines,
          ("[%s] #%s %s  %s%s%s"):format(
            p.status,
            p.thread_id,
            p.description:gsub("[\r\n]", " "),
            (p.tip_commit or ""):sub(1, 8),
            p.conflict and " [conflict]" or "",
            p.validation and (" [tests: " .. p.validation.exit_code .. "]") or ""
          )
        )
      end
      if #data.proposals == 0 then
        table.insert(lines, "No proposals")
      end
      buf = M.panel("Proposals", table.concat(lines, "\n"), "power-review-proposals", buf)
      local function send(entry, action, extra)
        local cmd = { "proposal", action, "--pr-url", url, "--proposal-id", entry.id }
        vim.list_extend(cmd, extra or {})
        M.run(cmd, function(result)
          if action == "diff" then
            M.panel("Proposal diff", result.diff, "diff")
            return
          end
          if action == "checkout" then
            M.select(
              "Edit and commit, then press u in Proposals",
              entry.proposal.files_changed or {},
              tostring,
              function(path)
                vim.cmd("edit " .. vim.fn.fnameescape(result.path .. "/" .. path))
              end
            )
            return
          end
          if action == "test" then
            M.panel("Test output", result.output, "log")
          end
          require("power-review.review").reload_async(url, render)
        end, { timeout = action == "test" and 605000 or 90000 })
      end
      local function map(key, fn)
        vim.keymap.set("n", key, function()
          local entry = data.proposals[vim.fn.line(".") - 2]
          if entry then
            fn(entry)
          end
        end, { buffer = buf, silent = true })
      end
      vim.keymap.set("n", "g", render, { buffer = buf })
      for key, action in pairs({
        ["<CR>"] = "diff",
        a = "approve",
        r = "reject",
        p = "apply",
        e = "checkout",
        t = "test",
        u = "revise",
        C = "continue",
        X = "abort",
      }) do
        map(key, function(entry)
          send(
            entry,
            action,
            action == "approve" and entry.proposal.tip_commit and { "--tip", entry.proposal.tip_commit } or {}
          )
        end)
      end
      map("P", function(entry)
        vim.ui.input({ prompt = "Apply and push to " .. session.source_branch .. "? (y/n) " }, function(answer)
          if answer == "y" then
            send(entry, "apply", { "--push" })
          end
        end)
      end)
      map("R", function(entry)
        vim.ui.input({ prompt = "Revision request: " }, function(note)
          if note and note ~= "" then
            send(entry, "request", { "--note", note })
          end
        end)
      end)
      map("s", function(entry)
        M.select("Keep changes in file", entry.proposal.files_changed or {}, tostring, function(file)
          vim.ui.input({ prompt = "Hunks (zero-based, comma separated; empty for entire file): " }, function(hunks)
            if not hunks then
              return
            end
            local extra = { "--file", file }
            if hunks ~= "" then
              vim.list_extend(extra, { "--hunks", hunks })
            end
            send(entry, "select", extra)
          end)
        end)
      end)
      map("c", function(entry)
        for _, thread in ipairs(require("power-review").get_current_session().threads) do
          if thread.id == entry.proposal.thread_id then
            M.thread(thread)
            return
          end
        end
      end)
    end)
  end
  render()
end

function M.thread(thread)
  local lines = { ("# Thread %d · %s"):format(thread.id, thread.status), thread.file_path or "PR discussion" }
  for _, c in ipairs(thread.comments) do
    if not c.is_deleted then
      table.insert(
        lines,
        ("\n## %s  ·  %s  ·  %d likes\n\n%s"):format(
          type(c.author) == "table" and c.author.name or c.author,
          c.updated_at or "",
          #(c.likes or {}),
          c.body
        )
      )
    end
  end
  M.panel("Discussion", table.concat(lines, "\n"))
end

function M.checks(session)
  M.run({ "checks", "--pr-url", session.pr_url, "--details" }, function(report)
    local lines, diagnostics = { "# Checks · " .. report.checked_at }, {}
    for _, item in ipairs(report.items) do
      table.insert(
        lines,
        ("- **%s** %s: %s%s"):format(item.state, item.kind, item.name, item.detail and " · " .. item.detail or "")
      )
      if item.url and item.url ~= "" then
        table.insert(lines, "  " .. item.url)
      end
      if item.kind == "diagnostic" or item.kind == "test" then
        table.insert(diagnostics, {
          filename = item.file or "",
          lnum = item.line or 1,
          text = item.name .. " " .. (item.detail or ""),
          type = "E",
        })
      end
    end
    vim.list_extend(lines, report.warnings or {})
    if #diagnostics > 0 then
      vim.fn.setqflist({}, " ", { title = "PowerReview checks", items = diagnostics })
      table.insert(lines, "\nUse :copen for failed tests and diagnostics.")
    end
    M.panel("Checks", table.concat(lines, "\n"))
    require("power-review.review").reload_async(session.pr_url)
  end, { timeout = 120000 })
end

return M
