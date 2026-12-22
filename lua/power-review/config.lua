--- PowerReview.nvim configuration module
--- Manages default config, user overrides, and per-repo settings.
--- Auth, git strategy, and provider config are owned by the CLI tool
--- (configured at $XDG_CONFIG_HOME/PowerReview/powerreview.json).
--- This module only holds UI-related config: keymaps, signs, panels, diff provider, CLI path.
local M = {}

---@type table
M._config = nil

--- Default configuration
---@return table
local function defaults()
  return {
    -- CLI tool configuration
    cli = {
      persistent = true, -- Reuse the CLI for asynchronous requests.
      idle_ms = 120000, -- Close an unused service; zero disables idle shutdown.
      structured = true, -- Set false for legacy CLI overrides (no workspace support).
      executable = "auto", -- Compatible PATH tool or pinned dnx. Strings/argv override detection.

      -- Timeout values for CLI operations (milliseconds).
      timeouts = {
        default = 30000, -- Default for most operations
        open = 60000, -- Opening a review (fetches PR data, sets up git)
        submit = 60000, -- Submitting all pending drafts to remote
        vote = 30000, -- Setting review vote
        sync = 30000, -- Syncing threads from remote
      },
    },

    -- Optional, separately installed review harness. Also accepts an argv prefix.
    reviewer = { executable = "powerreviewer" },

    -- UI configuration
    ui = {
      files = {
        provider = "neo-tree", -- "neo-tree" | "builtin" (| "telescope" future)
      },
      pickers = {
        provider = "telescope", -- "telescope" | "fzf-lua" | "snacks" | "mini.pick"
      },
      comments = {
        float = {
          width = 80,
          height = 20,
          border = "rounded",
        },
        panel = {
          position = "right", -- "right" | "bottom"
          width = 50,
          height = 15,
        },
        signs = {
          remote = "",
          draft = "",
          ai_draft = "󰚩",
        },
        preview_debounce = 150, -- Debounce delay (ms) for live markdown preview in comment editor
      },
      diff = {
        reuse_tab = true,
        provider = "native", -- "native" | "codediff" | "diffview"
      },
      virtual_text = {
        max_length = 80, -- Max length of inline virtual text previews (signs)
      },
      flash = {
        duration = 2000, -- Duration (ms) of flash highlights when navigating to comments
      },
      colors = {
        -- Colors for sign-related highlights (undercurl).
        -- Set to nil/false to use the default highlight group links instead.
        comment_undercurl = "#61afef", -- Undercurl color for remote comment signs
        draft_undercurl = "#98c379", -- Undercurl color for draft comment signs
        -- Colors for flash highlights
        flash_bg = "#3e4452", -- Background color for flash highlights
        flash_border = "#e5c07b", -- Undercurl/border color for flash column highlights
        -- Colors for subtle diff backgrounds
        diff_added = "#264a35", -- Background for added lines in diff
        diff_changed = "#2a3040", -- Background for changed lines in diff
        diff_deleted = "#4a2626", -- Background for deleted lines in diff
        diff_text = "#364060", -- Background for changed text within a line
        -- Statusline icon color
        statusline_fg = "#61afef", -- Foreground color for the statusline component
      },
      -- Neo-tree source configuration (passed to neo-tree setup by the user)
      -- This is the recommended config to add to neo-tree's power_review source:
      neotree = {
        window = {
          position = "left",
          width = 40,
          mappings = {
            ["<cr>"] = "open",
            ["o"] = "open",
            ["<C-v>"] = "open_vsplit",
            ["<C-x>"] = "open_split",
            ["<C-t>"] = "open_tabnew",
            ["a"] = "add_comment",
            ["v"] = "toggle_reviewed",
            ["V"] = "mark_all_reviewed",
            ["i"] = "show_file_details",
            ["R"] = "refresh",
            ["y"] = "copy_path",
          },
        },
        renderers = {
          pr_root = {
            { "indent" },
            { "icon" },
            { "name" },
            { "comment_count" },
            { "review_status" },
          },
          pr_dir = {
            { "indent" },
            { "icon" },
            { "name" },
          },
          pr_file = {
            { "indent" },
            { "review_status" },
            { "change_type" },
            { "icon" },
            { "comment_count" },
            { "name" },
            { "file_stats" },
          },
          message = {
            { "indent" },
            { "icon" },
            { "name" },
          },
        },
      },
    },

    -- Session file watcher (for real-time refresh when AI creates drafts)
    watcher = {
      enabled = true, -- Watch the session file for changes
      debounce_ms = 200, -- Debounce delay before reloading session on file change
      sync_seconds = 0, -- Opt-in remote refresh
    },
    inbox = { cache_first = true, refresh_seconds = 0 },
    diagnostics = false,
    remember_layout = true,

    -- Notifications
    notifications = {
      enabled = true, -- Master toggle for all notifications
      ai_activity = true, -- Notify when AI creates/edits/deletes drafts
      sync_complete = true, -- Notify when thread sync completes
      watcher = true, -- Notify when session file changes externally (e.g. AI agent via MCP)
      -- New-replies categories (Phase 3 of new-replies feature):
      -- replies_to_me fires when reviewers reply on threads where you (or AI on
      -- your behalf) participated. On by default — high-signal events.
      replies_to_me = true,
      -- replies_to_others fires for replies on threads neither you nor the AI
      -- participated in (full-PR awareness). Off by default to avoid toast
      -- noise on busy PRs; the visual badges in the panels still render
      -- regardless of this toggle.
      replies_to_others = false,
    },

    -- Keymaps
    keymaps = {
      discussions = "<leader>pG",
      workspace = "<leader>pW",
      timeline = "<leader>pH",
      open_review = "<leader>pr",
      list_sessions = "<leader>pl",
      toggle_files = "<leader>pf",
      toggle_comments = "<leader>pc",
      next_comment = "]r",
      prev_comment = "[r",
      add_comment = "<leader>pa",
      reply_comment = "<leader>pR",
      edit_comment = "<leader>pe",
      approve_comment = "<leader>pA",
      unapprove_comment = "<leader>pU",
      delete_comment = "<leader>pX",
      submit_all = "<leader>pS",
      set_vote = "<leader>pv",
      sync_threads = "<leader>ps",
      close_review = "<leader>pQ",
      delete_session = "<leader>pD",
      show_description = "<leader>pd",
      resolve_thread = "<leader>px",
      ai_drafts = "<leader>pi",
      mark_reviewed = "<leader>pm",
      mark_all_reviewed = "<leader>pM",
      check_iteration = "<leader>pI",
      iteration_diff = "<leader>pn",
      next_unreviewed = "]u",
      prev_unreviewed = "[u",
      -- New-replies feature (Phase 3 of new-replies feature). Set to a string
      -- (e.g. "<C-r>") to enable the keybind in the comments panel, or leave
      -- nil/false for no binding (the user can still call the underlying API
      -- directly via :PowerReview ack ...). Per the design decision, no key
      -- is hardcoded.
      ack_thread = nil,
    },

    -- Logging
    log = {
      level = "info", -- "debug" | "info" | "warn" | "error"
    },
  }
end

--- Deep merge two tables. Values from `override` take precedence.
---@param base table
---@param override table
---@return table
local function deep_merge(base, override)
  local result = vim.deepcopy(base)
  for k, v in pairs(override) do
    if type(v) == "table" and type(result[k]) == "table" and not vim.islist(v) then
      result[k] = deep_merge(result[k], v)
    else
      result[k] = vim.deepcopy(v)
    end
  end
  return result
end

--- Initialize configuration with user overrides
---@param opts? table User configuration
function M.setup(opts)
  M._config = deep_merge(defaults(), opts or {})
end

--- Get the full resolved configuration
---@return table
function M.get()
  if not M._config then
    M._config = defaults()
  end
  return M._config
end

--- Get UI configuration
---@return table
function M.get_ui_config()
  return M.get().ui
end

--- Get keymap configuration
---@return table
function M.get_keymaps()
  return M.get().keymaps
end

--- Get log level
---@return string
function M.get_log_level()
  return M.get().log.level
end

return M
