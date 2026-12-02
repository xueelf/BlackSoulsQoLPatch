module BSOPTS
  RESOLUTIONS = [
    "640x480",
    "1280x960",
    "1920x1440",
    "2560x1920"
  ]

  DEFAULTS = {
    :resolution  => "640x480",
    :fullscreen  => false,
    :bgm         => 100,
    :bgs         => 100,
    :me          => 100,
    :se          => 100,
    :always_dash => false
  }

  SWP_NOZORDER     = 0x0004
  SWP_NOACTIVATE   = 0x0010
  SWP_FRAMECHANGED = 0x0020
  SWP_SHOWWINDOW   = 0x0040
  GWL_STYLE        = -16
  GWL_EXSTYLE      = -20
  WS_POPUP         = 0x80000000
  WS_VISIBLE       = 0x10000000
  SPI_GETWORKAREA  = 0x0030
  SW_RESTORE       = 9
  GW_HWNDNEXT      = 2
  SM_CXSCREEN      = 0
  SM_CYSCREEN      = 1

  @config = nil
  @work_area = nil
  @window_handle = 0
  @fullscreen_saved = nil
  @return_to_title_options = false

  #--------------------------------------------------------------------------
  # Win32 helpers
  #--------------------------------------------------------------------------
  module Win32
    GET_ACTIVE_WINDOW              = Win32API.new("user32", "GetActiveWindow", "", "I")
    GET_FOREGROUND_WINDOW          = Win32API.new("user32", "GetForegroundWindow", "", "I")
    GET_TOP_WINDOW                 = Win32API.new("user32", "GetTopWindow", "I", "I")
    GET_WINDOW                     = Win32API.new("user32", "GetWindow", "II", "I")
    GET_WINDOW_THREAD_PROCESS_ID   = Win32API.new("user32", "GetWindowThreadProcessId", "IP", "I")
    GET_CURRENT_PROCESS_ID         = Win32API.new("kernel32", "GetCurrentProcessId", "", "I")
    GET_CLASS_NAME                 = Win32API.new("user32", "GetClassNameA", "IPI", "I")
    GET_WINDOW_RECT                = Win32API.new("user32", "GetWindowRect", "IP", "I")
    GET_CLIENT_RECT                = Win32API.new("user32", "GetClientRect", "IP", "I")
    GET_WINDOW_LONG                = Win32API.new("user32", "GetWindowLongA", "II", "I")
    SET_WINDOW_LONG                = Win32API.new("user32", "SetWindowLongA", "III", "I")
    SET_WINDOW_POS                 = Win32API.new("user32", "SetWindowPos", "IIIIIII", "I")
    SHOW_WINDOW                    = Win32API.new("user32", "ShowWindow", "II", "I")
    GET_SYSTEM_METRICS             = Win32API.new("user32", "GetSystemMetrics", "I", "I")
    SYSTEM_PARAMETERS_INFO         = Win32API.new("user32", "SystemParametersInfoA", "ILPI", "I")
  end

  class << self
    def config
      @config ||= load_config
    end

    def load_config
      config = DEFAULTS.dup

      if File.exist?(config_path)
        File.open(config_path, "rb") do |file|
          file.each_line do |line|
            line = line.strip
            next if line.empty? || line.start_with?("#")

            key, value = line.split("=", 2)

            case key.strip
            when "resolution"
              config[:resolution] = value.strip
            when "fullscreen"
              config[:fullscreen] = (value.to_i != 0)
            when "bgm"
              config[:bgm] = value.to_i
            when "bgs"
              config[:bgs] = value.to_i
            when "me"
              config[:me] = value.to_i
            when "se"
              config[:se] = value.to_i
            when "always_dash"
              config[:always_dash] = (value.to_i != 0)
            end
          end
        end
      end

      config
    end

    def save_config
      File.open(config_path, "wb") do |file|
        file.write("# BLACK SOULS QoL Patch\n")
        file.write("# This file is re-created automatically.\n")
        file.write("resolution=#{config[:resolution]}\n")
        file.write("fullscreen=#{config[:fullscreen] ? 1 : 0}\n")
        file.write("bgm=#{config[:bgm]}\n")
        file.write("bgs=#{config[:bgs]}\n")
        file.write("me=#{config[:me]}\n")
        file.write("se=#{config[:se]}\n")
        file.write("always_dash=#{config[:always_dash] ? 1 : 0}\n")
      end
    end

    def config_path
      "Options.ini"
    end

    def clamp_volume(value)
      value = 0 if value < 0
      value = 100 if value > 100
      value
    end

    def scale_volume(base, key)
      value = (base * config[key] / 100.0).round
      clamp_volume(value)
    end

    #------------------------------------------------------------------------
    # Window size
    #------------------------------------------------------------------------
    def work_area
      return @work_area if @work_area

      buffer = [0, 0, 0, 0].pack("l4")
      Win32::SYSTEM_PARAMETERS_INFO.call(SPI_GETWORKAREA, 0, buffer, 0)
      @work_area = buffer.unpack("l4")
    end

    def resolution_label
      config[:resolution].sub("x", " x ")
    end

    def cycle_resolution(direction)
      index = RESOLUTIONS.index(config[:resolution])
      index = (index + direction) % RESOLUTIONS.length
      config[:resolution] = RESOLUTIONS[index]
      save_config
      apply_window
    end

    def toggle_fullscreen
      config[:fullscreen] = !config[:fullscreen]
      save_config
      apply_window
    end

    def change_volume(key, delta)
      old_value = config[key]
      new_value = clamp_volume(old_value + delta)
      return false if new_value == old_value

      config[key] = new_value
      save_config
      Audio.bs_options_replay_bgm if key == :bgm
      Audio.bs_options_replay_bgs if key == :bgs
      true
    end

    def toggle_setting(key)
      config[key] = !config[key]
      save_config
    end

    def battle_log
      @battle_log ||= []
    end

    def reset_battle_log
      @battle_log = []
    end

    def add_battle_log(text)
      return if text.empty?
      return if text == "-" && battle_log.last == "-"

      battle_log << text
    end

    def replace_battle_log(text)
      return if text.empty?

      if battle_log.empty?
        add_battle_log(text)
      else
        battle_log[-1] = text
      end
    end

    def reset
      @config = DEFAULTS.dup
      save_config
      apply_window
      Audio.bs_options_replay_bgm
      Audio.bs_options_replay_bgs
    end

    #------------------------------------------------------------------------
    # Win32 window handling
    #------------------------------------------------------------------------
    def process_window?(handle)
      return false if handle == 0

      buffer = [0].pack("L")
      Win32::GET_WINDOW_THREAD_PROCESS_ID.call(handle, buffer)
      pid, = buffer.unpack("L")
      return false if pid != Win32::GET_CURRENT_PROCESS_ID.call

      name = "\0" * 256
      length = Win32::GET_CLASS_NAME.call(handle, name, 256)

      name[0, length] == "RGSS Player"
    end

    def find_window
      return @window_handle if @window_handle != 0 && process_window?(@window_handle)

      [Win32::GET_ACTIVE_WINDOW.call, Win32::GET_FOREGROUND_WINDOW.call].each do |handle|
        if process_window?(handle)
          @window_handle = handle
          return handle
        end
      end

      handle = Win32::GET_TOP_WINDOW.call(0)
      while handle != 0
        if process_window?(handle)
          @window_handle = handle
          return handle
        end
        handle = Win32::GET_WINDOW.call(handle, GW_HWNDNEXT)
      end

      0
    end

    def get_rect(api, handle)
      buffer = [0, 0, 0, 0].pack("l4")
      api.call(handle, buffer)
      buffer.unpack("l4")
    end

    def set_client_size(handle, client_width, client_height)
      Win32::SHOW_WINDOW.call(handle, SW_RESTORE)
      win_left, win_top, win_right, win_bottom = get_rect(Win32::GET_WINDOW_RECT, handle)
      _, _, client_right, client_bottom = get_rect(Win32::GET_CLIENT_RECT, handle)

      border_width = (win_right - win_left) - client_right
      border_height = (win_bottom - win_top) - client_bottom
      area_left, area_top, area_right, area_bottom = work_area
      window_width = client_width + border_width
      window_height = client_height + border_height
      x = area_left + (area_right - area_left - window_width) / 2
      y = area_top + (area_bottom - area_top - window_height) / 2
      Win32::SET_WINDOW_POS.call(handle, 0, x, y, window_width, window_height,
                                 SWP_NOZORDER | SWP_NOACTIVATE)
    end

    def apply_fullscreen(handle)
      if @fullscreen_saved.nil?
        rect = get_rect(Win32::GET_WINDOW_RECT, handle)
        style = Win32::GET_WINDOW_LONG.call(handle, GWL_STYLE)
        exstyle = Win32::GET_WINDOW_LONG.call(handle, GWL_EXSTYLE)
        @fullscreen_saved = [style, exstyle, rect]
      end
      Win32::SET_WINDOW_LONG.call(handle, GWL_STYLE, WS_POPUP | WS_VISIBLE)
      Win32::SET_WINDOW_LONG.call(handle, GWL_EXSTYLE, 0)
      width = Win32::GET_SYSTEM_METRICS.call(SM_CXSCREEN)
      height = Win32::GET_SYSTEM_METRICS.call(SM_CYSCREEN)
      Win32::SET_WINDOW_POS.call(handle, 0, 0, 0, width, height,
                                 SWP_NOZORDER | SWP_FRAMECHANGED | SWP_SHOWWINDOW)
    end

    def restore_from_fullscreen(handle)
      return if @fullscreen_saved.nil?

      style, exstyle, (left, top, right, bottom) = @fullscreen_saved
      Win32::SET_WINDOW_LONG.call(handle, GWL_STYLE, style)
      Win32::SET_WINDOW_LONG.call(handle, GWL_EXSTYLE, exstyle)
      Win32::SET_WINDOW_POS.call(handle, 0, left, top,
                                 right - left, bottom - top,
                                 SWP_NOZORDER | SWP_FRAMECHANGED)
      @fullscreen_saved = nil
    end

    def apply_window
      handle = find_window
      return if handle == 0

      if config[:fullscreen]
        apply_fullscreen(handle)
      else
        restore_from_fullscreen(handle)
        width, height = config[:resolution].split("x").map(&:to_i)
        set_client_size(handle, width, height)
      end
    end

    def start_settings(font)
      @settings_font = duplicate_font(font)
      SceneManager.call(Scene_BSOptions)
    end

    def duplicate_font(font)
      copy = Font.new
      copy.name = font.name
      copy.size = font.size
      copy.bold = font.bold
      copy.italic = font.italic
      copy.outline = font.outline
      copy.shadow = font.shadow
      copy
    end

    attr_reader :settings_font
    attr_accessor :return_to_title_options
  end
end

#==============================================================================
# Audio volume hooks
#==============================================================================
module Audio
  class << self
    alias_method :bs_options_original_bgm_play, :bgm_play
    def bgm_play(filename, volume = 100, pitch = 100, *rest)
      @bs_options_last_bgm = [filename, volume, pitch, rest]
      @bs_options_bgm_playing = true

      bs_options_original_bgm_play(filename, BSOPTS.scale_volume(volume, :bgm), pitch, *rest)
    end

    alias_method :bs_options_original_bgm_stop, :bgm_stop
    def bgm_stop
      @bs_options_bgm_playing = false

      bs_options_original_bgm_stop
    end

    alias_method :bs_options_original_bgs_play, :bgs_play
    def bgs_play(filename, volume = 100, pitch = 100, *rest)
      @bs_options_last_bgs = [filename, volume, pitch, rest]
      @bs_options_bgs_playing = true

      bs_options_original_bgs_play(filename, BSOPTS.scale_volume(volume, :bgs), pitch, *rest)
    end

    alias_method :bs_options_original_bgs_stop, :bgs_stop
    def bgs_stop
      @bs_options_bgs_playing = false

      bs_options_original_bgs_stop
    end

    alias_method :bs_options_original_me_play, :me_play
    def me_play(filename, volume = 100, pitch = 100, *rest)
      bs_options_original_me_play(filename, BSOPTS.scale_volume(volume, :me), pitch, *rest)
    end

    alias_method :bs_options_original_se_play, :se_play
    def se_play(filename, volume = 100, pitch = 100, *rest)
      bs_options_original_se_play(filename, BSOPTS.scale_volume(volume, :se), pitch, *rest)
    end

    def bs_options_replay_bgm
      return unless @bs_options_bgm_playing

      filename, volume, pitch, rest = @bs_options_last_bgm

      bs_options_original_bgm_play(filename, BSOPTS.scale_volume(volume, :bgm), pitch, *rest)
    end

    def bs_options_replay_bgs
      return unless @bs_options_bgs_playing

      filename, volume, pitch, rest = @bs_options_last_bgs

      bs_options_original_bgs_play(filename, BSOPTS.scale_volume(volume, :bgs), pitch, *rest)
    end
  end
end

#==============================================================================
# Options window
#==============================================================================
class Window_BSOptions < Window_Command
  COMMANDS = [
    [:fullscreen,  "options.display.mode"],
    [:resolution,  "options.display.resolution"],
    [:always_dash, "options.gameplay.dash"],
    [:bgm,         "options.audio.bgm"],
    [:bgs,         "options.audio.bgs"],
    [:me,          "options.audio.me"],
    [:se,          "options.audio.se"],
    [:reset,       "options.reset"]
  ]

  VOLUME_KEYS = [:bgm, :bgs, :me, :se]
  ITEM_PADDING = 4
  COLUMN_GAP = 8

  def initialize(x, y, font)
    @custom_font = font
    @layout_ready = false

    super(x, y)
  end

  def window_width
    calculate_layout(super * 2)
    @window_width
  end

  def calculate_layout(min_width)
    return if @layout_ready

    bitmap = Bitmap.new(1, 1)
    bitmap.font = @custom_font

    labels = @list.map { |command| command[:name].to_s }
    values = BSOPTS::RESOLUTIONS.map { |resolution| resolution.sub("x", " x ") }
    values << BSOPTS::TEXT["options.display.mode.fullscreen"]
    values << BSOPTS::TEXT["options.display.mode.window"]
    values << BSOPTS::TEXT["common.on"]
    values << BSOPTS::TEXT["common.off"]
    values << "100%"

    @label_width = labels.map { |text| bitmap.text_size(text).width }.max + ITEM_PADDING
    value_width = values.map { |text| bitmap.text_size(text).width }.max + ITEM_PADDING

    bitmap.dispose

    fixed_width = standard_padding * 2 + ITEM_PADDING + @label_width + COLUMN_GAP
    @window_width = [min_width, fixed_width + value_width].max
    @value_width = @window_width - fixed_width
    @layout_ready = true
  end

  def make_command_list
    COMMANDS.each do |symbol, key|
      add_command(BSOPTS::TEXT[key], symbol)
    end
  end

  def draw_item(index)
    rect = item_rect(index)

    contents.font = @custom_font
    change_color(normal_color)
    draw_text(rect.x + ITEM_PADDING, rect.y, @label_width, line_height, command_name(index))
    draw_text(rect.x + ITEM_PADDING + @label_width + COLUMN_GAP, rect.y,
              @value_width, line_height, value_text(index), 2)
  end

  def value_text(index)
    symbol = @list[index][:symbol]
    case symbol
    when :fullscreen
      BSOPTS::TEXT[BSOPTS.config[:fullscreen] ? "options.display.mode.fullscreen" : "options.display.mode.window"]
    when :resolution
      BSOPTS.resolution_label
    when :always_dash
      BSOPTS::TEXT[BSOPTS.config[:always_dash] ? "common.on" : "common.off"]
    when *VOLUME_KEYS
      "#{BSOPTS.config[symbol]}%"
    else
      ""
    end
  end

  def process_cursor_move
    return unless cursor_movable?

    last_index = @index
    cursor_down(true) if Input.repeat?(:DOWN)
    cursor_up(true) if Input.repeat?(:UP)

    if VOLUME_KEYS.include?(current_symbol)
      adjust_value(1) if Input.repeat?(:RIGHT)
      adjust_value(-1) if Input.repeat?(:LEFT)
    else
      adjust_value(1) if Input.trigger?(:RIGHT)
      adjust_value(-1) if Input.trigger?(:LEFT)
    end

    Sound.play_cursor if @index != last_index
  end

  def process_ok
    if current_symbol == :reset
      Sound.play_ok
      BSOPTS.reset
      refresh
    else
      adjust_value(1)
    end
  end

  def adjust_value(direction)
    symbol = current_symbol
    case symbol
    when :fullscreen
      BSOPTS.toggle_fullscreen
      Sound.play_cursor
    when :resolution
      BSOPTS.cycle_resolution(direction)
      Sound.play_cursor
    when :always_dash
      BSOPTS.toggle_setting(:always_dash)
      Sound.play_cursor
    when *VOLUME_KEYS
      Sound.play_cursor if BSOPTS.change_volume(symbol, direction * 5)
    else
      return
    end
    refresh
  end
end

#==============================================================================
# Options scene
#==============================================================================
class Scene_BSOptions < Scene_Base
  def start
    super
    create_background
    create_window
  end

  def create_background
    @background_sprite = Sprite.new
    @background_sprite.bitmap = SceneManager.background_bitmap
    @background_sprite.color.set(16, 16, 16, 128)
  end

  def create_window
    @window = Window_BSOptions.new(0, 0, BSOPTS.settings_font)
    @window.x = (Graphics.width - @window.width) / 2
    @window.y = (Graphics.height - @window.height) / 2
    @window.set_handler(:cancel, method(:return_scene))
  end

  def terminate
    super
    dispose_background
  end

  def dispose_background
    @background_sprite.dispose
  end
end

#==============================================================================
# Add the options command to the title screen and the pause menu
#==============================================================================
class Window_TitleCommand
  alias_method :bs_options_make_command_list, :make_command_list
  def make_command_list
    bs_options_make_command_list

    indent = @list.first[:name][/\A */]
    @list.insert(@list.size - 1,
                 {:name => indent + BSOPTS::TEXT["options.label.title"], :symbol => :bs_options,
                  :enabled => true, :ext => nil})
  end
end

class Scene_Base
  def command_bs_options
    BSOPTS.return_to_title_options = is_a?(Scene_Title)

    BSOPTS.start_settings(@command_window.contents.font)
  end
end

class Scene_Title
  alias_method :bs_options_create_command_window, :create_command_window
  def create_command_window
    bs_options_create_command_window

    @command_window.set_handler(:bs_options, method(:command_bs_options))
  end

  alias_method :bs_options_start, :start
  def start
    bs_options_start

    BSOPTS.apply_window
    if BSOPTS.return_to_title_options
      @command_window.select_symbol(:bs_options)
      BSOPTS.return_to_title_options = false
    end
  end
end

class Window_MenuCommand
  alias_method :bs_options_make_command_list, :make_command_list
  def make_command_list
    bs_options_make_command_list

    index = @list.index { |command| command[:symbol] == :save }

    @list.insert(index,
                 {:name => BSOPTS::TEXT["options.label.menu"], :symbol => :bs_options,
                  :enabled => true, :ext => nil})
  end
end

class Game_Player
  alias_method :bs_options_original_dash_rev?, :dash_rev?
  def dash_rev?
    return bs_options_original_dash_rev? unless BSOPTS.config[:always_dash]
    return false if @move_route_forcing
    return false if $game_map.disable_dash?
    return false if vehicle
    !Input.press?(:A)
  end
end

class Scene_Menu
  alias_method :bs_options_create_command_window, :create_command_window
  def create_command_window
    bs_options_create_command_window

    @command_window.set_handler(:bs_options, method(:command_bs_options))
  end
end

#==============================================================================
# Battle log
#==============================================================================
class Window_CombatLog < Window_Selectable
  # item_max is the number of visible rows, not the total battle log size.
  # @top_line is the index of the first visible line in BSOPTS.battle_log.
  def initialize
    super(0, 0, Graphics.width, Graphics.height)
    self.z = 300
    self.visible = false
    @top_line = 0
    refresh
  end

  def battle_log
    BSOPTS.battle_log
  end

  def visible_line_number
    (height - standard_padding * 2) / item_height
  end

  def item_max
    [battle_log.size, visible_line_number].min
  end

  def draw_item(index)
    text = battle_log[@top_line + index]
    rect = item_rect_for_text(index)
    if text == "-"
      draw_horz_line(rect.y)
    else
      draw_text_ex(rect.x, rect.y, text)
    end
  end

  def draw_horz_line(y)
    line_y = y + line_height / 2 - 1
    contents.fill_rect(4, line_y, contents_width - 8, 2, line_color)
  end

  def line_color
    color = text_color(0)
    color.alpha = 48
    color
  end

  def cursor_down(wrap = false)
    return if item_max <= 1

    if @index < item_max - 1
      super
    elsif @top_line + item_max < battle_log.size
      scroll_to(@top_line + 1)
    elsif wrap
      @top_line = 0
      select(0)
      refresh
    end
  end

  def cursor_up(wrap = false)
    return if item_max <= 1

    if @index > 0
      super
    elsif @top_line > 0
      scroll_to(@top_line - 1)
    elsif wrap
      @top_line = [battle_log.size - item_max, 0].max
      select(item_max - 1)
      refresh
    end
  end

  def cursor_pagedown
    scroll_to(@top_line + item_max)
  end

  def cursor_pageup
    scroll_to(@top_line - item_max)
  end

  def show
    super
    @top_line = [battle_log.size - visible_line_number, 0].max
    # Keep row 0 selected when the log is empty, matching Window_ItemList.
    @index = [item_max - 1, 0].max
    refresh
    activate
  end

  def hide
    deactivate
    super
  end

  private

  def scroll_to(top_line)
    top_line = [[top_line, 0].max, [battle_log.size - item_max, 0].max].min
    return if top_line == @top_line

    @top_line = top_line
    refresh
    Sound.play_cursor
  end
end

class Window_BattleLog
  alias_method :bs_options_add_text, :add_text
  def add_text(text)
    BSOPTS.add_battle_log(text)
    bs_options_add_text(text)
  end

  alias_method :bs_options_replace_text, :replace_text
  def replace_text(text)
    BSOPTS.replace_battle_log(text)
    bs_options_replace_text(text)
  end
end

class Window_ActorCommand
  alias_method :bs_options_make_command_list, :make_command_list
  def make_command_list
    bs_options_make_command_list
    return unless @actor

    add_command([BSOPTS::TEXT["battle.log"], 0], :battle_log)

    # Place the log command before escape.
    log_command = @list.pop
    escape_index = @list.index { |command| command[:symbol] == :escape }
    @list.insert(escape_index || @list.length, log_command)
    set_position if BattleCommand_Custom::ACTOR_MODE >= 2
  end

  # Keep late-added commands, such as weapon change, on later pages.
  def custom_visible_line_number
    escape_index = @list.index { |command| command[:symbol] == :escape }
    count = escape_index ? escape_index + 1 : @list.size
    rows = count / col_max + (count % col_max > 0 ? 1 : 0)
    min_rows, max_rows = BattleCommand_Custom::ACTOR_ROW
    [[rows, min_rows].max, max_rows].min
  end

  def cursor_down(wrap = false)
    return if item_max <= 1
    return if @bs_options_cursor_frame == Graphics.frame_count

    @bs_options_cursor_frame = Graphics.frame_count
    index = self.index + 1
    index = 0 if index >= item_max && wrap
    select(index) if index < item_max
  end

  def cursor_up(wrap = false)
    return if item_max <= 1
    return if @bs_options_cursor_frame == Graphics.frame_count

    @bs_options_cursor_frame = Graphics.frame_count
    index = self.index - 1
    index = item_max - 1 if index < 0 && wrap
    select(index) if index >= 0
  end
end

class Scene_Battle
  alias_method :bs_options_create_log_window, :create_log_window
  def create_log_window
    BSOPTS.reset_battle_log
    bs_options_create_log_window
  end

  alias_method :bs_options_create_all_windows, :create_all_windows
  def create_all_windows
    bs_options_create_all_windows
    create_combatlog_window
    @actor_command_window.set_handler(:battle_log, method(:open_combatlog))
  end

  def create_combatlog_window
    @combatlog_window = Window_CombatLog.new
    @combatlog_window.set_handler(:cancel, method(:close_combatlog))
  end

  def open_combatlog
    @actor_command_window.deactivate
    @combatlog_window.show
  end

  def close_combatlog
    @combatlog_window.hide
    @actor_command_window.activate
  end
end
