-- PowerReviewer owns the run. Bind callbacks to the originating review tab,
-- including when an investigation outlives the editor's current selection.
local tabs = require("power-review.tabs")
local view = require("power-review.ui.workspace")
local config = require("power-review.config")
local M = {}
local playgrounds = {}

M.actions = {
  "ask",
  "baseline",
  "cancel",
  "challenge",
  "drafts",
  "evidence",
  "explain",
  "findings",
  "history",
  "independent",
  "investigate",
  "leads",
  "plan",
  "playground",
  "rate",
  "replay",
  "report",
  "rereview",
  "reproduce",
  "resume",
  "review",
  "runs",
  "sidekick",
  "status",
  "suggest",
  "workbench",
}

local function current(s)
  local tab = tabs.current()
  local old = tab.reviewer
  if not old or old.url ~= s.pr_url or old.source ~= s.source_commit or old.target ~= s.target_commit then
    tab.reviewer = {
      url = s.pr_url,
      source = s.source_commit,
      target = s.target_commit,
      previous = old and old.url == s.pr_url and (old.run or old.previous) or nil,
    }
  end
  return tab.reviewer
end

local function invoke(s, args, callback, options)
  options = options or {}
  local cfg = config.get().reviewer
  local cmd = type(cfg.executable) == "table" and vim.deepcopy(cfg.executable) or { cfg.executable }
  vim.list_extend(cmd, args)
  vim.list_extend(cmd, { "--workspace", s.workspace or tabs.current().workspace or "default" })
  if cfg.config then
    vim.list_extend(cmd, { "--config", cfg.config })
  end
  local state = current(s)
  if options.attach and state.busy then
    return view.error("A review is already running")
  end
  local done = tabs.bind(function(err, result)
    local now = current(tabs.current().session)
    if options.rereview and result and now.url == state.url then
      now.run = result.run_id
    elseif state ~= now then
      return
    end
    if err then
      return view.error(err)
    end
    callback(result)
  end)
  local stderr = ""
  local system_opts = {
    text = true,
    stdin = options.stdin,
    stderr = function(_, chunk)
      if chunk then
        stderr = stderr .. chunk
        if options.attach then
          state.run = stderr:match('"run_id":"(%x+)"') or state.run
        end
      end
    end,
  }
  local exited = vim.schedule_wrap(function(result)
    if options.attach then
      state.busy = false
    end
    if result.code ~= 0 then
      return done(stderr ~= "" and stderr or "PowerReviewer exited with " .. result.code)
    end
    if options.markdown then
      return done(nil, result.stdout)
    end
    local decoded, value = pcall(vim.json.decode, result.stdout, { luanil = { object = true } })
    if not decoded then
      return done("Invalid response from PowerReviewer: " .. tostring(value))
    end
    done(nil, value)
  end)
  local ok, job = pcall(vim.system, cmd, system_opts, exited)
  if not ok then
    state.busy = false
    return view.error(tostring(job))
  end
  if options.attach then
    state.busy = true
  end
end

local function start(s, action, profile, callback)
  local state = current(s)
  if state.busy then
    return view.error("This review is already running. Use :PowerReview reviewer status")
  end
  local pin = { "snapshot", "prepare", "--pr-url", s.pr_url }
  if s.source_commit and s.target_commit then
    vim.list_extend(pin, { "--expected-source", s.source_commit, "--expected-target", s.target_commit })
  end
  view.run(pin, function(snap)
    if state ~= current(tabs.current().session) or state.busy then
      return
    end
    local args = { action == "plan" and "plan" or "review", s.pr_url, "--snapshot", snap.id }
    if action == "drafts" then
      table.insert(args, "--drafts")
    elseif action == "independent" then
      table.insert(args, "--independent")
    end
    if profile then
      vim.list_extend(args, { "--profile", profile })
    end
    state.run = nil
    state.snapshot = snap.id
    invoke(s, args, function(report)
      state.run = report.run_id
      callback(report)
    end, { attach = true })
  end)
end

local function inspect(s, run, leads)
  invoke(s, { "show", run }, function(report)
    local rows = vim.tbl_filter(function(item)
      return leads and (item.state == "lead" or item.state == "question") or not leads and item.state == "confirmed"
    end, report.findings)
    view.select("PowerReviewer", rows, function(item)
      return ("%s [%s] %s"):format(item.id, item.concern.severity, item.concern.title)
    end, function(item)
      local loc = item.concern.location
      require("power-review.ui.diff").open_file(s, loc.resource, function()
        local pair = require("power-review.ui.diff").get_current()
        local win = pair and pair[loc.aspect or "right"]
        if win and vim.api.nvim_win_is_valid(win) then
          vim.api.nvim_set_current_win(win)
          vim.api.nvim_win_set_cursor(win, { math.min(loc.start or 1, vim.api.nvim_buf_line_count(0)), 0 })
        end
      end)
    end)
  end)
end

local function normalized(path)
  local name = vim.fs.normalize(path)
  return vim.fn.has("win32") == 1 and name:lower() or name
end

function M.unsaved(id, workspace)
  local active = workspace or tabs.current().workspace or config.get().cli.workspace or "default"
  for _, buf in ipairs(vim.api.nvim_list_bufs()) do
    if vim.bo[buf].modified then
      local name = normalized(vim.api.nvim_buf_get_name(buf))
      for directory, owner in pairs(playgrounds) do
        if (not id or owner.id == id) and owner.workspace == active and vim.startswith(name, directory .. "/") then
          return true
        end
      end
    end
  end
  return false
end

function M.modified(s)
  return M.unsaved(s.id, s.workspace)
end

local function playground(s, run, path, opts, experiment)
  local args = { "playground", run }
  local side = opts.side or vim.b.power_review_side or "right"
  if path then
    vim.list_extend(args, { "--file", path })
  end
  if experiment then
    vim.list_extend(args, { "--experiment", experiment })
  elseif side == "left" then
    vim.list_extend(args, { "--variant", "base" })
  end
  local state = tabs.current()
  invoke(s, args, function(result)
    playgrounds[normalized(result.directory)] = { id = s.id, workspace = s.workspace or "default" }
    vim.cmd("tabnew")
    tabs.link(vim.api.nvim_get_current_tabpage(), state)
    vim.cmd("tcd " .. vim.fn.fnameescape(result.directory))
    if result.path and vim.fn.filereadable(result.path) == 1 then
      vim.cmd.edit(vim.fn.fnameescape(result.path))
      vim.api.nvim_win_set_cursor(0, { math.min(opts.line1, vim.api.nvim_buf_line_count(0)), 0 })
      vim.b.power_reviewer_playground = {
        run = run,
        url = s.pr_url,
        workspace = s.workspace,
        variant = result.variant,
        directory = result.directory,
        file = path,
        first = opts.line1,
        last = opts.line2,
        source = result.revision,
        side = side,
      }
    end
    vim.notify("[PowerReviewer] Editable copy: " .. result.directory)
  end)
end

function M.dispatch(s, path, args, opts)
  local action = args[1] == "playground" and "playground" or args[2] or "review"
  local extra = args[1] == "playground" and args[2] or args[3]
  local state = current(s)
  local cfg = config.get().reviewer
  local scratch = vim.b.power_reviewer_playground
  if scratch and scratch.variant ~= "scratch" and scratch.source ~= s.source_commit and scratch.side == "right" then
    return view.error("Playground was opened at an earlier revision")
  end
  if action == "baseline" then
    return invoke(s, { "baseline", "--format", "markdown" }, function(data)
      view.panel("Reviewer baseline", data)
    end, { markdown = true })
  end
  if action == "plan" or action == "review" or action == "drafts" or action == "independent" then
    return start(s, action, extra or cfg.profile, function(report)
      if action == "plan" then
        view.panel("Review plan", vim.inspect(report.plan), "lua")
      else
        vim.notify("[PowerReviewer] " .. report.summary)
      end
    end)
  end
  if action == "runs" then
    return invoke(s, { "list", "--url", s.pr_url }, function(rows)
      view.select("Reviewer runs", rows, function(row)
        return ("%s %s %s"):format(row.started, row.reviewer, row.id)
      end, function(row)
        state.run = row.id
        state.snapshot = row.target.snapshot
        vim.notify("[PowerReviewer] Selected " .. row.id)
      end)
    end)
  end
  local side = scratch and scratch.side or vim.b.power_review_side or "right"
  path = scratch and scratch.file or path
  local first = scratch and scratch.first or opts.line1
  local last = scratch and scratch.last or opts.line2
  local text = table.concat(vim.api.nvim_buf_get_lines(0, opts.line1 - 1, opts.line2, false), "\n")
  if action == "suggest" then
    if not scratch or side ~= "right" or scratch.variant == "scratch" then
      return view.error("Select replacement lines in the right-side playground first")
    end
    return require("power-review.ui.comment_float").open_comment_editor({
      session = s,
      file_path = path,
      line = first,
      line_end = last,
      side = "right",
      expected_commit = scratch.source,
      initial_body = "```suggestion\n" .. text .. "\n```",
    })
  end
  local function perform(run)
    if action == "workbench" then
      local function open(selected_run, file, location, experiment)
        playground(s, selected_run, file, {
          line1 = location.start or 1,
          line2 = location["end"] or location.start or 1,
          side = location.aspect,
        }, experiment)
      end
      return require("power-review.ui.reviewer").show(s, run, invoke, open)
    end
    if action == "rate" then
      return require("power-review.ui.reviewer").rate(s, run, extra, invoke)
    end
    if action == "rereview" then
      local cmd = { "rereview", run }
      if extra == "drafts" then
        table.insert(cmd, "--drafts")
      end
      return invoke(s, cmd, function(data)
        view.panel("Re-review", data.summary)
      end, { attach = true, rereview = true })
    end
    if action == "playground" then
      return playground(s, run, path, opts, extra)
    end
    if action == "findings" or action == "leads" then
      return inspect(s, run, action == "leads")
    end
    if action == "report" then
      return invoke(s, { "show", run, "--format", "markdown" }, function(report)
        view.panel("PowerReviewer", report)
      end, { markdown = true })
    end
    if action == "sidekick" then
      local installed, cli = pcall(require, "sidekick.cli")
      if not installed then
        return view.error("Install sidekick.nvim to send review context")
      end
      local message = ("PowerReview workspace %s, URL %s. PowerReviewer run %s. %s (%s:%d-%d).\n%s\n%s"):format(
        s.workspace or "default",
        s.pr_url,
        run,
        path or "",
        side,
        first,
        last,
        text,
        table.concat(args, " ", 3)
      )
      return cli.send({ msg = message })
    end
    if action == "ask" or action == "investigate" then
      local function ask(question)
        if not question or question == "" then
          return
        end
        local cmd = { action, run, "--question", question }
        if path then
          vim.list_extend(cmd, { "--file", path, "--line", tostring(first), "--end", tostring(last), "--side", side })
        end
        if scratch then
          table.insert(cmd, "--overlay-stdin")
        end
        invoke(s, cmd, function(answer)
          view.panel("Investigation", answer.summary)
        end, { stdin = scratch and text or nil })
      end
      if extra then
        return ask(table.concat(args, " ", 3))
      end
      return vim.ui.input({ prompt = "Ask PowerReviewer: " }, ask)
    end
    local cmd = { action, run }
    if action == "explain" or action == "challenge" or action == "reproduce" then
      if not extra then
        return view.error("Supply a finding or experiment ID")
      end
      vim.list_extend(cmd, { action == "reproduce" and "--experiment" or "--finding", extra })
    elseif action == "evidence" and extra then
      vim.list_extend(cmd, { "--id", extra })
    elseif action == "replay" then
      vim.list_extend(cmd, { "--from", extra or "verify" })
    elseif not vim.tbl_contains({ "history", "evidence", "status", "resume", "cancel" }, action) then
      return view.error("Unknown reviewer operation: " .. action)
    end
    invoke(s, cmd, function(data)
      view.panel("Reviewer " .. action, data.summary or vim.inspect(data), data.summary and "markdown" or "lua")
    end, { attach = action == "replay" or action == "resume" })
  end
  local run = scratch and scratch.run or state.run or (action == "rereview" and state.previous)
  if action == "workbench" and extra then
    run = extra
  end
  if run then
    return perform(run)
  end
  if action == "workbench" or action == "rereview" then
    return invoke(s, { "list", "--url", s.pr_url }, function(rows)
      view.select("Choose a previous review", rows, function(row)
        return ("%s %s %s"):format(row.started, row.reviewer, row.id)
      end, function(row)
        state.run = row.id
        perform(row.id)
      end)
    end)
  end
  if vim.tbl_contains({ "ask", "investigate", "playground", "sidekick" }, action) then
    return start(s, "plan", cfg.profile, function(report)
      perform(report.run_id)
    end)
  end
  view.error("Use :PowerReview reviewer review or :PowerReview reviewer runs first")
end

return M
