local M = {}
local cli = require("power-review.cli")
local config = require("power-review.config")
local view = require("power-review.ui.workspace")
local tabs = require("power-review.tabs")
local diff = require("power-review.ui.diff")

local function selected_file(session)
  return vim.b.power_review_path
    or require("power-review.ui.signs")._resolve_review_file_path(vim.api.nvim_get_current_buf(), session)
end

local function position(line)
  if line then
    vim.api.nvim_win_set_cursor(0, { math.min(math.max(1, line), vim.api.nvim_buf_line_count(0)), 0 })
  end
end

local function layout_path(session)
  local prefix = session.workspace and session.workspace ~= "default" and (session.workspace .. "/") or ""
  return vim.fn.stdpath("state") .. "/power-review/" .. prefix .. session.id .. ".json"
end

function M.remember(session)
  if not config.get().remember_layout then
    return
  end
  local path = layout_path(session)
  local state = tabs.current()
  local d = diff.get_current()
  local cursor = d and d.right and vim.api.nvim_win_is_valid(d.right) and vim.api.nvim_win_get_cursor(d.right)[1]
  local data = { file = d and d.file_path, line = cursor or nil }
  for _, name in ipairs({ "comments", "files", "drafts" }) do
    data[name] = (state.panels[name] or {})._visible
  end
  vim.fn.mkdir(vim.fs.dirname(path), "p")
  vim.fn.writefile({ vim.json.encode(data) }, path)
end

function M.restore(session)
  if not config.get().remember_layout or vim.fn.filereadable(layout_path(session)) == 0 then
    return
  end
  local ok, data = pcall(vim.json.decode, table.concat(vim.fn.readfile(layout_path(session)), "\n"))
  if not ok or type(data) ~= "table" then
    return
  end
  vim.schedule(function()
    if (tabs.current().session or {}).id ~= session.id or tabs.current().workspace ~= session.workspace then
      return
    end
    if data.comments then
      require("power-review.ui.comments_panel").open(session)
    end
    if data.files then
      require("power-review.ui.files_panel").open(session)
    end
    if data.drafts then
      require("power-review.ui.drafts").open(session)
    end
    if data.file and require("power-review.ui.signs")._is_review_file(session, data.file) then
      diff.open_file(session, data.file, function()
        position(data.line)
      end)
    end
  end)
end

function M.completion(buf, session)
  session = session or tabs.current().session
  if not session then
    return
  end
  for _, trigger in ipairs({ "@", "#" }) do
    local matches = {}
    local people = trigger == "@"
    for _, entry in ipairs(people and session.reviewers or session.work_items) do
      if entry.id then
        local text = people and (entry.name or entry.display_name or entry.id)
          or ("#" .. entry.id .. " " .. (entry.title or ""))
        table.insert(
          matches,
          { word = people and ("@<" .. entry.id .. ">") or ("#" .. entry.id), abbr = text, menu = entry.state or "" }
        )
      end
    end
    vim.keymap.set("i", trigger, function()
      if #matches > 0 then
        vim.schedule(function()
          if vim.api.nvim_get_current_buf() == buf and vim.fn.mode() == "i" then
            vim.fn.complete(vim.fn.col(".") - 1, matches)
          end
        end)
      end
      return trigger
    end, { buffer = buf, expr = true })
  end
end

local function start_local(args)
  local cmd = { "open", "--repo-path", vim.fn.getcwd() }
  local mode = args[2] or "working-tree"
  if mode == "working-tree" or mode == "staged" then
    table.insert(cmd, "--" .. mode)
    if args[3] == "--include-untracked" then
      table.insert(cmd, args[3])
    end
  elseif mode == "commit" then
    vim.list_extend(cmd, { "--commit", args[3] or "HEAD" })
  else
    vim.list_extend(cmd, { "--base", mode, "--head", args[3] or "HEAD" })
  end
  view.run(cmd, function(data)
    local session = cli._adapt_session_result(data)
    if tabs.current().session and tabs.current().session.id ~= session.id then
      vim.cmd("tabnew")
    end
    require("power-review")._set_current_session(session)
    local review = require("power-review.review")
    review._navigate_to_review(session)
    review._start_watcher(session)
    require("power-review.watcher").render(tabs.current())
    vim.notify("[PowerReview] " .. session.pr_title .. " · " .. #session.files .. " files")
  end)
end

local function dashboard(session)
  view.run({ "status", "--pr-url", session.pr_url }, function(b)
    local m = b.metadata
    local lines = {
      "# " .. b.title,
      b.source .. " → " .. b.target,
      "",
      ("Review: %d/%d · %d changed · %d unread"):format(
        m.review.reviewed_files,
        m.files.total,
        m.review.changed_since_review,
        b.unread
      ),
      ("Drafts: %d · pending: %d · discussions: %d"):format(
        m.draft_operations.draft,
        m.draft_operations.pending,
        m.threads.active
      ),
    }
    for agent, count in pairs(b.agents or {}) do
      table.insert(lines, agent .. ": " .. count .. "/" .. m.files.total)
    end
    for _, reason in ipairs(b.readiness.blockers) do
      table.insert(lines, "- Blocker: " .. reason)
    end
    for _, reason in ipairs(b.readiness.warnings) do
      table.insert(lines, "- " .. reason)
    end
    table.insert(
      lines,
      "\nf files   c catch up   d drafts   r replies   p proposals   b checks   u unresolved   g discussions   t timeline"
    )
    local buf = view.panel("Dashboard", table.concat(lines, "\n"))
    for key, name in pairs({
      f = "files",
      c = "catchup",
      d = "drafts",
      r = "replies",
      p = "proposals",
      b = "checks",
      u = "unresolved",
      g = "discussions",
      t = "timeline",
    }) do
      vim.keymap.set("n", key, "<cmd>PowerReview " .. name .. "<cr>", { buffer = buf })
    end
  end)
end

local function catchup(s)
  require("power-review.review").sync_threads(function(err)
    if err then
      view.error(err)
      return
    end
    local current = tabs.current().session
    view.run({ "catchup", "--pr-url", s.pr_url }, function(data)
      local title = ("Catch up · %d commits, %d replies, %d stale drafts"):format(
        data.new_commits,
        data.replies.total_comments,
        #data.outdated
      )
      local items = {}
      for _, group in ipairs(data.replies.threads) do
        for _, t in ipairs(current.threads) do
          if t.id == group.thread_id then
            table.insert(items, { label = "Reply #" .. t.id .. " " .. group.comments[1].body_preview, thread = t })
          end
        end
      end
      for _, item in ipairs(data.files) do
        local file = item.file.path
        table.insert(items, {
          label = (item.changed and "Changed  " or item.reviewed and "Follow up  " or "Review  ") .. file,
          file = file,
          since = item.changed and current.checkpoints[file] ~= nil,
        })
      end
      for _, id in ipairs(data.outdated) do
        table.insert(items, { label = "Stale draft " .. id, id = id })
      end
      view.select(title, items, function(i)
        return i.label
      end, function(item)
        if item.thread then
          view.thread(item.thread)
        elseif item.id then
          vim.cmd("PowerReview drafts")
        else
          diff.open_file(current, item.file, nil, { since = item.since })
        end
      end)
    end)
  end)
end

local function mutate(args)
  cli.mutate(args, function(err)
    if err then
      view.error(err)
    else
      vim.notify("[PowerReview] Updated")
    end
  end)
end

local function permalink(s, path, opts, target)
  local cmd = { "permalink", "--pr-url", s.pr_url }
  if tonumber(target) then
    vim.list_extend(cmd, { "--thread-id", target })
  elseif path and target ~= "pr" then
    vim.list_extend(cmd, { "--file", path })
    if target ~= "file" then
      vim.list_extend(
        cmd,
        { "--line", tostring(opts.line1), "--end", tostring(opts.line2), "--side", vim.b.power_review_side or "right" }
      )
    end
  end
  view.run(cmd, function(result)
    vim.fn.setreg('"', result.url)
    if vim.fn.has("clipboard") == 1 then
      vim.fn.setreg("+", result.url)
    end
    vim.notify(result.url)
  end)
end

function M.dispatch(name, args, opts)
  if name == "workspace" or name == "workspaces" then
    return require("power-review.ui.cockpit").choose_workspace(args[2])
  end
  if name == "cockpit" or name == "discussions" then
    return require("power-review.ui.cockpit").open(args[2], args[3])
  end
  if name == "timeline" or name == "snapshot" or name == "track" then
    return require("power-review.ui.cockpit").inspect(name, args[2])
  end
  if name == "mentions" then
    return view.mentions(args[2] == "unread")
  end
  if name == "events" then
    return view.events()
  end
  if name == "repos" then
    return view.run({ "repos", "list" }, function(data)
      local lines = { "# Repository inventory" }
      for _, repo in ipairs(data.items) do
        table.insert(
          lines,
          ("- **%s** %s  %s"):format(repo.availability, repo.key, repo.path or repo.working_path or "")
        )
      end
      vim.list_extend(lines, data.warnings or {})
      view.panel("Repositories", table.concat(lines, "\n"))
    end)
  end
  if name == "inbox" then
    return view.inbox(args)
  end
  if name == "local" then
    return start_local(args)
  end
  if name == "doctor" then
    return view.run({ "doctor" }, function(data)
      view.panel("Doctor", vim.inspect(data), "lua")
    end)
  end
  local s = tabs.current().session
  if name == "pr" then
    return view.manage(s, args)
  end
  local pr = { "--pr-url", s.pr_url }
  local path = selected_file(s)
  local line = vim.fn.line(".")
  if name == "workbench" then
    return require("power-review.reviewer").dispatch(s, path, { "reviewer", "workbench", args[2] }, opts)
  end
  if name == "artifacts" then
    local operation = args[2] == "clean" and "clean" or "list"
    local cmd = { "artifacts", operation, unpack(pr) }
    if args[3] then
      vim.list_extend(cmd, { "--id", args[3] })
    end
    local function show(items)
      local lines = { "# Review artifacts" }
      for _, entry in ipairs(items) do
        local a = entry.artifact
        table.insert(lines, ("- %s · %s · %s"):format(a.owner.kind, entry.state, a.id))
        table.insert(lines, "  " .. a.directory)
      end
      view.panel("Artifacts", table.concat(lines, "\n"))
    end
    if operation == "list" then
      return view.run(cmd, show)
    end
    if require("power-review.reviewer").modified(s) then
      return view.error("Save or discard your unsaved playground changes before cleanup")
    end
    return view.run(vim.list_extend(vim.deepcopy(cmd), { "--dry-run" }), function(items)
      local count = #vim.tbl_filter(function(item)
        return item.state == "would_remove"
      end, items)
      if count > 0 and vim.fn.confirm("Remove " .. count .. " managed artifacts?", "&Yes\n&No", 2) == 1 then
        view.run(cmd, show)
      else
        show(items)
      end
    end)
  end
  if name == "reviewer" or name == "playground" then
    return require("power-review.reviewer").dispatch(s, path, args, opts)
  end
  if name == "assessments" then
    return view.run({ "assessments", unpack(pr) }, function(items)
      local lines = { "# Reviewer assessments" }
      for _, item in ipairs(items) do
        local result = item.result
        table.insert(lines, "")
        table.insert(lines, ("## %s: %s"):format(item.origin.reviewer_id, result.conclusion))
        table.insert(lines, result.summary)
        table.insert(lines, ("Run `%s` · comparison `%s`"):format(item.origin.execution_id, result.comparison))
      end
      view.panel("Assessments", table.concat(lines, "\n"))
    end)
  end
  if name == "dashboard" then
    return dashboard(s)
  end
  if name == "proposals" then
    return view.proposals(s)
  end
  if name == "checks" then
    return view.checks(s)
  end
  if name == "commits" then
    return view.run({ "commits", unpack(pr) }, function(results)
      view.select("PR commits", results, function(commit)
        return commit.commitId:sub(1, 8) .. " " .. (commit.comment or "")
      end, function(commit)
        if not s.repo_path then
          return view.panel("Commit", vim.inspect(commit), "lua")
        end
        view.run({ "open", "--repo-path", s.repo_path, "--commit", commit.commitId }, function(data)
          local session = cli._adapt_session_result(data)
          vim.cmd("tabnew")
          require("power-review")._set_current_session(session)
          local review = require("power-review.review")
          review._navigate_to_review(session)
          review._start_watcher(session)
          vim.cmd("PowerReview unreviewed")
        end)
      end)
    end)
  end
  if name == "preview" then
    return view.run({ "submit", "--dry-run", unpack(pr) }, function(result)
      local lines = { "# Pending operations · revision " .. result.revision }
      for _, item in ipairs(result.operations) do
        local op = item.operation
        local text = op.body or require("power-review.session_helpers").draft_action_label(op)
        table.insert(
          lines,
          ("\n## %s%s · %s\n\n%s"):format(
            item.blocked and "Blocked: " or "",
            op.operation_type,
            op.file_path or "",
            text
          )
        )
      end
      view.panel("Submit preview", table.concat(lines, "\n"))
    end)
  end
  if name == "transfer" then
    if not s.local_review or not args[2] then
      return view.error("In a local review use transfer <opened-pr-url>")
    end
    return view.run({ "transfer", "--value", args[2], unpack(pr) }, function(result)
      vim.notify(("[PowerReview] Copied %d drafts, skipped %d"):format(#result.copied, #result.skipped))
    end)
  end
  if name == "readiness" then
    return view.run({ "readiness", unpack(pr) }, function(result)
      local lines = { result.ready and "# Ready" or "# Needs attention" }
      for _, reason in ipairs(result.blockers) do
        table.insert(lines, "- Blocker: " .. reason)
      end
      for _, reason in ipairs(result.warnings) do
        table.insert(lines, "- " .. reason)
      end
      view.panel("Readiness", table.concat(lines, "\n"))
    end)
  end
  if name == "catchup" then
    return catchup(s)
  end
  if name == "undo" then
    return mutate({ "undo", unpack(pr) })
  end
  if name == "permalink" then
    return permalink(s, path, opts, args[2])
  end
  if name == "diagnostics" then
    tabs.current().diagnostics = not (
      tabs.current().diagnostics == nil and config.get().diagnostics or tabs.current().diagnostics
    )
    require("power-review.ui.signs").refresh()
    if args[2] == "trouble" and pcall(require, "trouble") then
      vim.cmd("Trouble diagnostics toggle")
    end
  elseif name == "worktree" then
    local root = s.worktree_path or s.repo_path
    if not root then
      return view.error("No local repository")
    end
    if pcall(require, "oil") then
      require("oil").open(root)
    else
      vim.cmd("edit " .. vim.fn.fnameescape(root))
    end
  elseif name == "work_items" then
    view.select("Work items", s.work_items, function(w)
      return "#" .. w.id .. " [" .. w.state .. "] " .. w.title
    end, function(w)
      if (w.url or ""):match("^https?://") then
        vim.ui.open(w.url)
      end
    end)
  elseif name == "compare" then
    local file = args[4] or path
    if not file or not tonumber(args[2]) then
      return view.error("compare <from> [to] [file]")
    end
    diff.open_file(s, file, nil, { from = args[2], to = args[3] })
  elseif name == "iterations" or name == "history" then
    view.run({ name, unpack(pr) }, function(data)
      view.select(name, data, function(i)
        return (i.at or ("#" .. i.id))
          .. " "
          .. (i.kind or "iteration")
          .. " "
          .. (i.file or "")
          .. " "
          .. (i.commit or i.source_commit or ""):sub(1, 8)
      end, function(i)
        if name == "iterations" then
          require("power-review.review").reload_async(s.pr_url, function()
            if path then
              diff.open_file(s, path, nil, { to = i.id })
            else
              vim.notify(vim.inspect(i))
            end
          end)
        elseif i.file then
          diff.open_file(s, i.file)
        end
      end)
    end)
  elseif name == "suggest" then
    local text = table.concat(vim.api.nvim_buf_get_lines(0, opts.line1 - 1, opts.line2, false), "\n")
    require("power-review.ui.comment_float").open_comment_editor({
      session = s,
      file_path = path,
      line = opts.line1,
      line_end = opts.line2,
      side = vim.b.power_review_side,
      expected_commit = vim.b.power_review_source,
      base_iteration = vim.b.power_review_base_iteration,
      initial_body = "```suggestion\n" .. text .. "\n```",
    })
  elseif name == "template" then
    view.run({ "rules", unpack(pr) }, function(data)
      local templates = vim.tbl_extend(
        "force",
        { question = "Question: ", nit = "Nit: ", suggestion = "Suggestion: " },
        data.review.templates or {}
      )
      view.select("Comment template", vim.tbl_keys(templates), tostring, function(key)
        require("power-review.ui").add_comment({ initial_body = templates[key] })
      end)
    end)
  elseif name == "unreviewed" then
    view.run({ "unreviewed", unpack(pr) }, function(files)
      view.select("Unreviewed", files, function(f)
        return f.path
      end, function(f)
        diff.open_file(s, f.path)
      end)
    end)
  elseif name == "hunks" then
    if not path then
      return view.error("Select a changed file first")
    end
    view.run({ "hunks", "--file", path, unpack(pr) }, function(items)
      view.select("Hunks", items, function(h)
        return h.patch:match("[^\n]+")
      end, function(h)
        diff.open_file(s, path, function()
          position(tonumber(h.patch:match("%+(%d+)")))
        end)
      end)
    end)
  elseif name == "ack" then
    local id = tonumber(args[2])
    if not id then
      for _, t in ipairs(s.threads) do
        if t.file_path == path and t.line_start == line then
          id = t.id
          break
        end
      end
    end
    if not id then
      return view.error("ack <thread-id>")
    end
    mutate({ "ack", "--thread-id", tostring(id), unpack(pr) })
  elseif name == "replies" then
    view.run({ "replies", "--scope", args[2] or "to_me", unpack(pr) }, function(data)
      view.select("Unread", data.threads, function(t)
        return "#" .. t.thread_id .. " " .. t.comments[1].body_preview
      end, function(t)
        for _, thread in ipairs(s.threads) do
          if thread.id == t.thread_id then
            view.thread(thread)
          end
        end
      end)
    end)
  elseif name == "search" or name == "unresolved" then
    local cmd = { "threads", unpack(pr) }
    if name == "unresolved" then
      table.insert(cmd, "--unresolved")
    end
    if args[2] then
      vim.list_extend(cmd, { "--search", table.concat(args, " ", 2) })
    end
    view.run(cmd, function(data)
      view.select("Discussions", data, function(t)
        return "#" .. t.id .. " " .. (t.file_path or "PR") .. " " .. ((t.comments[1] or {}).body or "")
      end, view.thread)
    end)
  elseif name == "findings" or name == "reanchor" then
    local items = {}
    for _, d in ipairs(s.drafts) do
      if
        name == "reanchor" and d.outdated
        or name == "findings"
          and d.finding
          and (not args[2] or d.finding.severity == args[2] or args[2] == "blocking" and d.finding.blocking or args[2] == d.author)
      then
        table.insert(items, d)
      end
    end
    view.select(name, items, function(d)
      return (d.finding and d.finding.severity or "stale") .. " " .. d.file_path .. " " .. d.body
    end, function(d)
      if name == "reanchor" and path then
        mutate({
          "reanchor",
          "--draft-id",
          d.id,
          "--file",
          path,
          "--line-start",
          tostring(line),
          "--side",
          vim.b.power_review_side or "right",
          unpack(pr),
        })
      else
        diff.open_file(s, d.file_path, function()
          position(d.line_start)
        end)
      end
    end)
  end
end

return M
