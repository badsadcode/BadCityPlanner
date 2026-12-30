@tool
extends EditorPlugin

const WorldImport := preload("world_import.gd")

var _import: WorldImport


func _enter_tree() -> void:
	_import = WorldImport.new()
	add_scene_post_import_plugin(_import)


func _exit_tree() -> void:
	remove_scene_post_import_plugin(_import)
