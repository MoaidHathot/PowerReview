-- All grouping, identity and anchor decisions come from Core. Each row keeps
-- its original workspace/operation so a combined view can never mutate it.
local M = {}
local cli = require("power-review.cli")
local tabs = require("power-review.tabs")
local view = require("power-review.ui.workspace")

local function clean(value)
  return ((value or ""):gsub("[\r\n]", " "))
end

function M.choose_workspace(name)
  local function choose(selected)
    if not selected then
      return
    end
    if #selected > 64 or not selected:match("^[%w_%-]+$") then
      return view.error("Invalid workspace name")
    end
    local old = tabs.current()
    selected = selected:lower()
    if old.session and old.workspace == selected then
      return M.open()
    end
    -- Never retarget a tab with live mappings, prompts or watcher callbacks.
    vim.cmd("tabnew")
    tabs.current().workspace = selected
    local function ready()
      vim.notify("[PowerReview] Workspace: " .. selected .. " · open a review or use :PowerReview sessions")
    end
    if not old.session then
      return ready()
    end
    local url = old.session.pr_url
    view.run({ "session", "--pr-url", url }, function(result)
      if result.found == false then
        return ready()
      end
      local s = cli.adapt_session(result)
      require("power-review")._set_current_session(s)
      local review = require("power-review.review")
      review._navigate_to_review(s)
      review._start_watcher(s)
      M.open()
    end)
  end
  if name then
    return choose(name)
  end
  view.run({ "workspaces" }, function(data)
    view.select("Review workspace", data.workspaces, function(w)
      return w == data.active and w .. " (active)" or w
    end, choose)
  end)
end

function M.inspect(name, arg)
  local s = tabs.current().session
  local args = { "--pr-url", s.pr_url }
  if name == "timeline" then
    local cmd = { "timeline", "--limit", "500", unpack(args) }
    if arg then
      vim.list_extend(cmd, { "--draft-id", arg })
    end
    local function load(offset)
      view.run(vim.list_extend(vim.deepcopy(cmd), { "--offset", tostring(offset) }), function(data)
        local rows = { "# Review timeline · " .. (s.workspace or "default") .. " · " .. data.total .. " events" }
        for _, event in ipairs(data.items) do
          local origin = event.origin or {}
          table.insert(
            rows,
            clean(
              ("%s  %s  %s  %s  %s  %s  %s"):format(
                event.at,
                event.kind,
                origin.reviewer_id or event.actor or "",
                origin.client_id or "",
                origin.execution_id or "",
                event.file or "",
                event.id or ""
              )
            )
          )
        end
        if data.total > offset + #data.items then
          return load(math.max(0, data.total - 500))
        end
        view.panel("Timeline", table.concat(rows, "\n"))
      end)
    end
    return load(arg and 0 or math.max(0, #(s.history or {}) - 500))
  end
  if name == "track" and not arg then
    return view.select("Check draft location", s.drafts, function(d)
      return (d.file_path or "") .. " · " .. clean(d.body)
    end, function(d)
      if d then
        M.inspect("track", d.id)
      end
    end)
  end
  local cmd = { "snapshot", name == "track" and "track" or "prepare", unpack(args) }
  if name == "track" then
    vim.list_extend(cmd, { "--draft-id", arg })
  end
  view.run(cmd, function(data)
    view.panel(name, vim.inspect(data), "lua")
  end)
end

local function query(page)
  local cmd = { "comments", "locations", "--pr-url", page.url, "--group-by", page.mode, "--details" }
  if page.selection then
    vim.list_extend(cmd, { "--workspaces", page.selection })
  end
  return cmd
end

local function render(state, page, data)
  local s = state.session
  local lines, rows, groups = {}, {}, {}
  local function add(text, group, member)
    lines[#lines + 1] = clean(text)
    if group then
      rows[#lines] = { group = group, member = member }
    end
  end
  local progress = require("power-review.session_helpers").get_review_progress(s)
  add(
    ("%s · %s · %d/%d files reviewed · %d locations · %s"):format(
      s.pr_title,
      page.selection and (page.selection .. " (read-only)") or s.workspace or "default",
      progress.reviewed,
      progress.total,
      data.total,
      page.mode
    )
  )
  add(
    "Enter inspect · o diff · ]c/[c location · ]p/[p page · / filter · R refresh · f files · t history · q close"
  )
  if not page.selection then
    add("a approve · u unapprove · e edit · x delete · s preview · b checks · p proposals")
  end
  if page.filter then
    add("Filter: " .. page.filter)
  end
  local function member(g, item, indent)
    local op = item.operation or {}
    local severity = (op.finding or {}).severity or ""
    local text = ("%s%s · %s · %s %s · %s"):format(
      indent,
      item.workspace,
      item.author or item.kind,
      item.status,
      severity,
      clean(item.body)
    )
    if not page.filter or text:lower():find(page.filter, 1, true) then
      add(text, g, item)
    end
    for _, reply in ipairs(item.draft_replies or {}) do
      member(g, reply, indent .. "  ↳ ")
    end
  end
  for _, g in ipairs(data.items) do
    local range = g.start and (":" .. g.start .. "–" .. g["end"]) or ""
    local first = #lines + 1
    add(("%s%s  [%s · %s]  %d"):format(g.file or "Pull request", range, g.side, g.kind, #g.members), g)
    for _, item in ipairs(g.members) do
      member(g, item, "  ")
    end
    if page.filter and #lines == first then
      lines[first], rows[first] = nil, nil
    else
      groups[#groups + 1] = first
    end
  end
  if #groups == 0 then
    add("No matching discussions")
  end
  for _, warning in ipairs(data.warnings or {}) do
    add("Warning: " .. warning)
  end
  local win = vim.fn.bufwinid(page.buf)
  local cursor = win > 0 and vim.api.nvim_win_get_cursor(win)[1] or 1
  local old = page.rows and page.rows[cursor]
  page.rows, page.groups, page.total, page.revisions = rows, groups, data.total, data.revisions
  view.panel("Review", table.concat(lines, "\n"), nil, page.buf)
  if win > 0 then
    for n, row in pairs(rows) do
      if
        old
        and (
          (old.member and row.member and old.member.id == row.member.id)
          or (not old.member and not row.member and old.group.id == row.group.id)
        )
      then
        cursor = n
      end
    end
    vim.api.nvim_win_set_cursor(win, { math.min(cursor, #lines), 0 })
  end
end

function M.refresh(state)
  local page = state.cockpit
  if not page or not vim.api.nvim_buf_is_valid(page.buf) or not state.session or state.session.id ~= page.session then
    return
  end
  page.generation = page.generation + 1
  local generation = page.generation
  local cmd = query(page)
  vim.list_extend(cmd, { "--offset", tostring(page.offset), "--limit", "50" })
  cli.run_async(cmd, function(err, data)
    if state.cockpit ~= page or generation ~= page.generation or not vim.api.nvim_buf_is_valid(page.buf) then
      return
    end
    if err then
      return view.error(err)
    end
    if page.offset > 0 and #data.items == 0 then
      page.offset = 0
      return M.refresh(state)
    end
    render(state, page, data)
  end)
end

function M.open(mode, selection)
  local state = tabs.current()
  local s = state.session
  local old = state.cockpit
  local buf = view.panel("Review", "Loading discussions…", "power-review-cockpit", old and old.buf)
  local page = {
    buf = buf,
    session = s.id,
    url = s.pr_url,
    selection = selection,
    mode = mode or "hunk",
    offset = 0,
    generation = 0,
  }
  state.cockpit = page
  local function map(key, fn)
    vim.keymap.set("n", key, function()
      if state ~= tabs.current() or state.cockpit ~= page or not state.session or state.session.id ~= page.session then
        return
      end
      fn((page.rows or {})[vim.fn.line(".")])
    end, { buffer = buf, silent = true })
  end
  map("R", function()
    M.refresh(state)
  end)
  map("/", function()
    vim.ui.input({ prompt = "Filter this page by reviewer, status, severity or text: " }, function(value)
      if value == nil or state ~= tabs.current() then
        return
      end
      page.filter = value ~= "" and value:lower() or nil
      M.refresh(state)
    end)
  end)
  for _, dir in ipairs({ -1, 1 }) do
    map(dir == 1 and "]p" or "[p", function()
      local offset = page.offset + dir * 50
      if offset >= 0 and offset < (page.total or 0) then
        page.offset = offset
        M.refresh(state)
      end
    end)
    map(dir == 1 and "]c" or "[c", function()
      local line = vim.fn.line(".")
      local target
      for _, n in ipairs(page.groups or {}) do
        if dir * (n - line) > 0 and (not target or math.abs(n - line) < math.abs(target - line)) then
          target = n
        end
      end
      if target then
        vim.api.nvim_win_set_cursor(0, { target, 0 })
      end
    end)
  end
  map("<CR>", function(row)
    if not row then
      return
    end
    local args = query(page)
    vim.list_extend(args, { "--location-id", row.group.id, "--context", "4" })
    view.run(args, function(result)
      local g = result.items[1]
      if not g then
        return M.refresh(state)
      end
      local lines = { "# " .. (g.file or "Pull request") .. " · " .. g.side, "" }
      if g.context then
        for i, text in ipairs(g.context.lines) do
          table.insert(lines, ("    %5d  %s"):format(g.context.start + i - 1, text))
        end
      end
      for _, item in ipairs(g.members) do
        table.insert(lines, "\n## " .. (item.author or item.kind) .. " · " .. item.workspace .. " · " .. item.status)
        if item.discussion then
          for _, comment in ipairs(item.discussion.comments) do
            if not comment.is_deleted then
              table.insert(lines, "\n" .. (comment.author.name or "") .. ": " .. (comment.body or ""))
            end
          end
        else
          table.insert(lines, item.body or "")
        end
        for _, reply in ipairs(item.draft_replies or {}) do
          table.insert(lines, "\nDraft reply: " .. (reply.body or ""))
        end
      end
      view.panel("Discussion", table.concat(lines, "\n"))
    end)
  end)
  map("o", function(row)
    if not row or not row.group.file or selection then
      return
    end
    local g = row.group
    local path = g.file
    for _, file in ipairs(state.session.files) do
      if file.original_path == path and g.side == "left" then
        path = file.path
      end
    end
    local diff = require("power-review.ui.diff")
    diff.open_file(state.session, path, function()
      local win = (diff.get_current() or {})[g.side]
      if win and vim.api.nvim_win_is_valid(win) then
        local line = row.member and row.member.anchor.start or g.start or 1
        vim.api.nvim_set_current_win(win)
        vim.api.nvim_win_set_cursor(
          win,
          { math.max(1, math.min(line, vim.api.nvim_buf_line_count(vim.api.nvim_win_get_buf(win)))), 0 }
        )
      end
    end)
  end)
  for key, command in pairs({ f = "files", t = "timeline", b = "checks", p = "proposals", s = "preview" }) do
    map(key, function()
      if not selection or key == "f" or key == "t" then
        vim.cmd("PowerReview " .. command)
      end
    end)
  end
  for key, verb in pairs({ a = "approve", u = "unapprove", x = "delete", e = "edit" }) do
    map(key, function(row)
      local item = row and row.member
      if selection or not item or not item.draft_id or item.workspace ~= state.workspace then
        return
      end
      local revision = page.revisions[item.workspace]
      if revision ~= state.session.revision then
        return require("power-review.watcher").reload(s.pr_url, function()
          M.refresh(state)
        end)
      end
      local function change(body)
        if
          state ~= tabs.current()
          or state.cockpit ~= page
          or not state.session
          or state.session.id ~= page.session
        then
          return
        end
        local cmd =
          { "comment", verb, "--draft-id", item.draft_id, "--pr-url", s.pr_url, "--revision", tostring(revision) }
        if body then
          table.insert(cmd, "--body-stdin")
        end
        cli.mutate(cmd, function(err)
          if err then
            view.error(err)
          end
        end, { stdin = body })
      end
      if verb == "edit" then
        vim.ui.input({ prompt = "Edit draft: ", default = item.body }, function(body)
          if body and body ~= "" then
            change(body)
          end
        end)
      elseif verb == "delete" then
        vim.ui.select({ "Cancel", "Delete" }, { prompt = "Delete this draft?" }, function(v)
          if v == "Delete" then
            change()
          end
        end)
      else
        change()
      end
    end)
  end
  M.refresh(state)
end

return M
