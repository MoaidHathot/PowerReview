-- View an immutable report with a separate local human rating overlay.
local view = require("power-review.ui.workspace")
local tabs = require("power-review.tabs")
local M = {}
local grades = { "excellent", "useful", "valid_but_unnecessary", "incorrect", "duplicate", "needs_investigation" }

function M.rate(s, run, finding, invoke, refresh)
  if not finding then
    return view.error("Choose a finding, e.g. :PowerReview reviewer rate f1")
  end
  local bound = tabs.bind(function(_, rating)
    invoke(s, { "rate", run, "--finding", finding, "--rating", rating }, function()
      if refresh then
        refresh()
      else
        vim.notify("[PowerReviewer] " .. finding .. ": " .. rating)
      end
    end)
  end)
  view.select("Rate " .. finding, grades, function(label)
    return (label:gsub("_", " "))
  end, function(label)
    bound(nil, label)
  end)
end

local function render(data)
  local report = data.report
  local lines, rows = {}, {}
  local function add(text, item)
    table.insert(lines, (text:gsub("[\r\n]", " ")))
    rows[#lines] = item
  end
  local function section(title, items, label)
    if not items or #items == 0 then
      return
    end
    add("")
    add(("## %s (%d)"):format(title, #items))
    for _, item in ipairs(items) do
      add("  " .. label(item), item)
    end
  end

  add("# " .. data.title .. " · iteration " .. (data.metadata.iteration or "—"))
  add(data.status.run.reviewer .. " · " .. data.status.run.id)
  add("Enter inspect  o code  e evidence  g grade  d draft  a ask  c challenge  p play  r reproduce  R refresh")
  local progress = data.status.progress
  add(
    ("%d/%d slices · %d agent calls · %d tools · %.1fs"):format(
      progress.completed_slices,
      progress.planned_slices,
      progress.agent_calls,
      progress.tool_calls,
      progress.elapsed_seconds
    )
  )
  if not report then
    add(data.status.running and "Running: " .. table.concat(progress.active, ", ") or "Stopped. Use reviewer resume.")
    section("Activity", data.activity, function(e)
      return ("%d %s · %s"):format(e.sequence, e.kind, e.step)
    end)
    return lines, rows
  end
  add(report.conclusion .. " · " .. report.summary)
  local rated = {}
  for _, rating in ipairs(data.ratings) do
    rated[rating.finding] = rating.rating
  end
  local function issue(f)
    return ("%s [%s] %s  %s"):format(f.id, f.concern.severity, f.concern.title, rated[f.id] or "")
  end
  local confirmed = vim.tbl_filter(function(f)
    return f.state == "confirmed"
  end, report.findings)
  local others = vim.tbl_filter(function(f)
    return f.state == "lead" or f.state == "question"
  end, report.findings)
  section("Findings", confirmed, issue)
  section("Investigation leads and questions", others, issue)
  section("Follow-ups", report.follow_ups, function(f)
    return ("%s · %s · %s → %s · %s"):format(
      f.title,
      f.thread or "local",
      f.thread_state or "—",
      f.outcome,
      f.action
    )
  end)
  section("Experiments", data.experiments, function(e)
    return e.source .. " · " .. (e.hypothesis or e.id)
  end)
  section("Previous assessments", data.history, function(r)
    return (r.iteration or "—") .. " · " .. r.summary
  end)
  section("Coverage", report.coverage, function(p)
    local loc = data.locations and data.locations[p.part]
    local anchor = loc and (loc.resource .. ":" .. (loc.start or "file")) or p.part
    return p.part .. " · " .. p.state .. " · " .. anchor .. " " .. (p.reason or "")
  end)
  section("Limitations", report.limitations, tostring)
  section("Execution details", data.activity, function(e)
    return ("%d %s · %s"):format(e.sequence, e.kind, e.step)
  end)
  return lines, rows
end

function M.show(s, run, invoke, open)
  local buf
  local function refresh()
    invoke(s, { "workbench", run }, function(data)
      if data.metadata.url ~= s.pr_url or data.metadata.workspace ~= s.workspace then
        return view.error("This run belongs to a different review")
      end
      local lines, rows = render(data)
      buf = view.panel("PowerReviewer workbench", table.concat(lines, "\n"), "markdown", buf)
      local function bind(key, action)
        vim.keymap.set("n", key, function()
          local item = rows[vim.fn.line(".")]
          if item then
            action(item)
          end
        end, { buffer = buf, silent = true })
      end
      local function inspect(item)
        local function display(result)
          view.panel("Reviewer detail", vim.inspect(result), "lua")
        end
        if item.concern then
          invoke(s, { "explain", run, "--finding", item.id }, display)
        elseif item.previous then
          invoke(s, { "history", run }, function(history)
            for _, finding in ipairs(history.findings) do
              if finding.key == item.previous then
                return display({ reassessment = item, previous = finding })
              end
            end
            display(item)
          end)
        elseif item.hypothesis then
          invoke(s, { "evidence", run, "--id", item.id }, display)
        elseif item.run_id then
          M.show(s, item.run_id, invoke, open)
        else
          display(item)
        end
      end
      local function current()
        local session = tabs.current().session
        return session
          and session.pr_url == data.metadata.url
          and session.workspace == data.metadata.workspace
          and session.source_commit == data.metadata.source
          and session.target_commit == data.metadata.target
      end
      bind("<CR>", inspect)
      bind("e", inspect)
      bind("g", function(item)
        if item.concern then
          M.rate(s, run, item.id, invoke, refresh)
        end
      end)
      bind("o", function(item)
        if not current() then
          return view.error("Historical comparison. Inspect the original evidence with Enter.")
        end
        local loc = item.concern and item.concern.location or item.part and data.locations[item.part]
        if loc then
          local diff = require("power-review.ui.diff")
          diff.open_file(s, loc.resource, function()
            local pair = diff.get_current()
            local win = pair and pair[loc.aspect or "right"]
            if win and vim.api.nvim_win_is_valid(win) then
              vim.api.nvim_set_current_win(win)
              vim.api.nvim_win_set_cursor(win, { math.min(loc.start or 1, vim.api.nvim_buf_line_count(0)), 0 })
            end
          end)
        end
      end)
      bind("d", function(item)
        if not item.concern or item.private or not current() then
          return view.error("Select a shareable, current finding")
        end
        for i, draft in ipairs(data.report.drafts) do
          if draft.finding == item.id and not draft.reply_to then
            if data.report.receipt and data.report.receipt.draft_ids[i] then
              return vim.cmd("PowerReview drafts")
            end
            local loc = item.concern.location
            return require("power-review.ui.comment_float").open_comment_editor({
              session = s,
              file_path = loc.resource,
              line = loc.start,
              line_end = loc["end"],
              side = loc.aspect,
              expected_commit = data.metadata.source,
              initial_body = draft.body,
            })
          end
        end
        view.error("No new top-level draft proposed for this item")
      end)
      bind("p", function(item)
        if item.hypothesis then
          open(run, item.files[1], {}, item.id)
        elseif item.concern then
          open(run, item.concern.location.resource, item.concern.location)
        end
      end)
      bind("r", function(item)
        if item.hypothesis then
          invoke(s, { "reproduce", run, "--experiment", item.id }, function(result)
            view.panel("Reproduction", vim.inspect(result), "lua")
          end)
        end
      end)
      local function answer(result)
        view.panel("Investigation", result.summary)
      end
      bind("c", function(item)
        if item.concern then
          invoke(s, { "challenge", run, "--finding", item.id }, answer)
        end
      end)
      bind("a", function(item)
        if item.concern then
          vim.ui.input({ prompt = "Ask about " .. item.id .. ": " }, function(question)
            if question and question ~= "" then
              invoke(s, { "ask", run, "--finding", item.id, "--question", question }, answer)
            end
          end)
        end
      end)
      vim.keymap.set("n", "R", refresh, { buffer = buf, silent = true })
    end)
  end
  refresh()
end

return M
