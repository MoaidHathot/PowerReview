--- PowerReview.nvim statusline integration
--- Provides functions for lualine and other statusline plugins.
--- Shows review mode indicator, PR info, draft counts, and per-file comment counts.
local M = {}

--- Check if a review session is currently active.
---@return boolean
function M.is_active()
  local pr = require("power-review")
  return pr._current_session ~= nil
end

--- Resolve the current buffer's file path relative to the review session.
--- Returns nil if the buffer isn't part of the review.
---@param session PowerReview.ReviewSession
---@return string|nil file_path
local function resolve_current_file(session)
  local signs = require("power-review.ui.signs")
  local bufnr = vim.api.nvim_get_current_buf()

  -- First check if signs already tracks this buffer (fast path)
  local info = signs._attached_bufs[bufnr]
  if info and info.session_id == session.id and info.workspace == session.workspace then
    return info.file_path
  end

  -- Fallback: try to resolve from buffer name
  return signs._resolve_review_file_path(bufnr, session)
end

--- Get the statusline display string for lualine.
--- Returns a formatted string with review icon, PR number, draft count,
--- and per-file comment count for the current buffer.
--- Returns empty string when no review is active (use M.is_active as cond).
---@return string
function M.get()
  local pr = require("power-review")
  local session = pr._current_session
  if not session then
    return ""
  end

  local helpers = require("power-review.session_helpers")
  local counts = helpers.get_draft_counts(session)
  local progress = helpers.get_review_progress(session)

  local parts = {}
  if session.workspace and session.workspace ~= "default" then
    table.insert(parts, "[" .. session.workspace .. "]")
  end
  -- Review mode icon + PR identifier
  table.insert(
    parts,
    session.local_review and (" Local " .. session.local_review.mode) or string.format(" PR #%d", session.pr_id)
  )

  -- Iteration number (if tracked)
  if session.iteration_id and session.iteration_id > 0 then
    table.insert(parts, string.format("#%d", session.iteration_id))
  end

  -- Review progress (if any files have been reviewed or changed)
  if progress.total > 0 then
    local reviewed = progress.reviewed or 0
    local unreviewed = progress.total - reviewed
    local prog_parts = {}
    table.insert(prog_parts, string.format("%d/%d", reviewed, progress.total))
    if progress.changed > 0 then
      table.insert(prog_parts, string.format("%d", progress.changed))
    end
    local bracket = "[" .. table.concat(prog_parts, " ") .. "]"
    if unreviewed > 0 then
      bracket = bracket .. string.format(" %d unreviewed", unreviewed)
    end
    table.insert(parts, bracket)
  end

  -- Draft counts (only if there are any)
  if counts.total + counts.actions_total > 0 then
    local draft_parts = {}
    if counts.draft > 0 then
      table.insert(draft_parts, counts.draft .. " draft")
    end
    if counts.pending > 0 then
      table.insert(draft_parts, counts.pending .. " pending")
    end
    if counts.actions_draft > 0 then
      table.insert(draft_parts, counts.actions_draft .. " action")
    end
    if counts.actions_pending > 0 then
      table.insert(draft_parts, counts.actions_pending .. " action pending")
    end
    if #draft_parts > 0 then
      table.insert(parts, "[" .. table.concat(draft_parts, ", ") .. "]")
    end
  end

  -- Per-file comment count for current buffer
  local file_path = resolve_current_file(session)
  if file_path then
    local active, resolved, drafts = helpers.file_counts(session, file_path)
    local total = active + resolved + drafts
    if total > 0 then
      local file_parts = {}
      if active > 0 then
        table.insert(file_parts, active .. "")
      end
      if resolved > 0 then
        table.insert(file_parts, resolved .. "")
      end
      if drafts > 0 then
        table.insert(file_parts, drafts .. "")
      end
      table.insert(parts, " " .. table.concat(file_parts, " "))
    end
  end

  return table.concat(parts, " ")
end

--- Lualine-compatible component table.
--- Usage in lualine config:
---   require("power-review.statusline").lualine()
--- Returns a table that lualine can use directly in a section.
---@return table lualine_component
function M.lualine()
  local colors = require("power-review.config").get().ui.colors or {}
  return {
    M.get,
    cond = M.is_active,
    color = { fg = colors.statusline_fg or "#61afef", gui = "bold" },
  }
end

return M
