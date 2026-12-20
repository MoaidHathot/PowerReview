local cli = require("power-review.cli")
local helpers = require("power-review.session_helpers")

-- Keep immutable per-revision snapshots. A stale or incompatible base must
-- cause a fresh read instead of a partial merge into the wrong revision.
return function(current, update)
  if current.workspace and update.workspace ~= current.workspace then
    return nil
  end
  if update.session then
    return cli.adapt_session(update.session)
  end
  if update.id ~= current.id or update.previous_revision ~= current.revision then
    return nil
  end
  if update.unchanged then
    return current
  end
  local changes = update.changes
  if not changes or update.revision ~= current.revision + 1 then
    return nil
  end
  local edit = changes.last_change
  if not edit or edit.previous_updated_at ~= current.updated_at or edit.history_start ~= #(current.history or {}) then
    return nil
  end
  local s = vim.tbl_extend("force", {}, current)
  s.revision, s.updated_at, s.metadata = update.revision, update.updated_at, changes.metadata
  if #(changes.history or {}) > 0 then
    s.history = vim.list_extend({}, current.history or {})
    vim.list_extend(s.history, changes.history)
  end
  local paths = {}
  if #(edit.draft_ids or {}) > 0 then
    local operations = vim.tbl_extend("force", {}, changes.upsert or {})
    local remove = {}
    for _, id in ipairs(changes.removed or {}) do
      remove[id] = true
    end
    local function touch(op)
      if op.file_path then
        local path = op.file_path:gsub("\\", "/")
        local file = helpers.index(current).files[path]
        paths[file and file.path or path] = true
      end
    end
    for _, op in pairs(operations) do
      touch(op)
    end
    for _, op in ipairs(current.draft_operations or {}) do
      if remove[op.id] or operations[op.id] then
        touch(op)
      else
        operations[op.id] = op
      end
    end
    local drafts = cli.adapt_session({ draft_operations = operations })
    s.draft_operations, s.drafts, s.draft_actions = drafts.draft_operations, drafts.drafts, drafts.draft_actions
  end
  if changes.review then
    local r = changes.review
    s.reviewed_files, s.changed_since_review = r.reviewed_files or {}, r.changed_since_review or {}
    s.reviewed_iteration_id, s.reviewed_source_commit = r.reviewed_iteration_id, r.reviewed_source_commit
    s.checkpoints, s.agent_checkpoints = r.checkpoints or {}, r.agent_checkpoints or {}
    paths = nil -- progress may affect every row
  end
  helpers.index(s, current)
  return s, paths
end
