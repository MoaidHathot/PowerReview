-- Keep Nui's previous rendered line range, and restore selection by logical ID
-- even when sorting or inserting a row has changed the line number.
return function(tree, split, nodes)
  if not split.winid or not vim.api.nvim_win_is_valid(split.winid) then
    return
  end
  local cursor = vim.api.nvim_win_get_cursor(split.winid)
  local selected = tree:get_node(cursor[1])
  local expanded = {}
  for id, node in pairs(tree.nodes.by_id) do
    if node:is_expanded() then
      expanded[id] = true
    end
  end
  tree:set_nodes(nodes)
  for id in pairs(expanded) do
    local node = tree:get_node(id)
    if node then
      node:expand()
    end
  end
  tree:render()
  if selected then
    local _, line = tree:get_node(selected:get_id())
    cursor[1] = line or math.min(cursor[1], vim.api.nvim_buf_line_count(split.bufnr))
    vim.api.nvim_win_set_cursor(split.winid, cursor)
  end
end
