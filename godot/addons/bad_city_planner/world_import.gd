@tool
extends EditorScenePostImportPlugin
## Runs whenever Godot imports a 3D file. Files that come from Bad City Planner get what glTF cannot
## carry: collision, lamps that shine, sound areas, and scenes of yours in place of objects.
##
## The exporter puts the data of every object, road, area and note in the metadata "extras" of its
## node. docs/gltf-export.md in the repository describes it.

## Things you should be able to drive through.
const WITHOUT_COLLISION := ["nature.bush"]
## Scenes and models here replace all objects of the type they are named after: building.house.tscn or building.house.glb.
const MODEL_FOLDER := "res://models/"

var _scene: Node
## One collision shape per mesh, because equal objects share their mesh.
var _shapes: Dictionary = {}


func _post_process(scene: Node) -> void:
	_scene = scene
	_shapes.clear()
	var nodes := scene.find_children("*", "Node3D", true, false)
	if nodes.any(func(n: Node) -> bool: return not data_of(n).is_empty()):
		# Without a type, because an own model may have replaced nodes further down the list.
		for node in nodes:
			if is_instance_valid(node):
				_complete(node)
	_scene = null
	_shapes.clear()


## The data of the entity that a node stands for, or an empty dictionary.
static func data_of(node: Node) -> Dictionary:
	var extras: Variant = node.get_meta("extras", {})
	return extras if extras is Dictionary and extras.has("kind") and extras.has("id") else {}


func _complete(node: Node3D) -> void:
	var data := data_of(node)
	match data.get("kind", ""):
		"object":
			_complete_object(node, data)
		"road":
			# Only bridges and tunnels have a mesh of their own.
			_add_collision(node)
		"":
			# Water has no collision: you fall in, as you should.
			if node.get_parent().name == "Ground" and node.name != "Sea" and not _is_in_object(node):
				_add_collision(node)


## Models from the library can have parts with any name.
func _is_in_object(node: Node) -> bool:
	while node != _scene:
		if data_of(node).get("kind", "") == "object":
			return true
		node = node.get_parent()
	return false


func _complete_object(node: Node3D, data: Dictionary) -> void:
	var type: String = data["type"]
	node.add_to_group(type, true)
	if _use_own_model(node, type):
		return
	if type not in WITHOUT_COLLISION:
		_add_collision(node)
		# An object with a model from the library has its meshes in the nodes below.
		for part: Node3D in node.find_children("*", "MeshInstance3D", true, false):
			_add_collision(part)
	match type:
		"prop.streetlight":
			_add_lamp(node, data)
		"marker.sound":
			_add_sound(node, data["properties"])


func _add_collision(node: Node3D) -> void:
	var instance := node as MeshInstance3D
	if instance == null or instance.mesh == null:
		return
	if not _shapes.has(instance.mesh):
		_shapes[instance.mesh] = instance.mesh.create_trimesh_shape()
	var body := StaticBody3D.new()
	var collision := CollisionShape3D.new()
	collision.shape = _shapes[instance.mesh]
	_add(node, body, "Body")
	_add(body, collision, "Shape")


func _add_lamp(node: Node3D, data: Dictionary) -> void:
	var size: Array = data["size"]
	var lamp := SpotLight3D.new()
	# Below the head of the lamp, looking down.
	lamp.position = Vector3(size[0] * 0.3, size[1] * 0.92, 0)
	lamp.rotation_degrees.x = -90
	lamp.light_color = Color(data["color"])
	lamp.light_energy = 6
	lamp.spot_range = size[1] * 2.5
	lamp.spot_angle = 65
	lamp.distance_fade_enabled = true
	lamp.distance_fade_begin = 150
	lamp.distance_fade_length = 50
	_add(node, lamp, "Lamp")
	lamp.add_to_group("streetlights", true)


func _add_sound(node: Node3D, properties: Dictionary) -> void:
	var player := AudioStreamPlayer3D.new()
	player.max_distance = properties.get("radius", 20)
	var file: String = str(properties.get("sound", ""))
	if not file.is_empty():
		var path := file if file.begins_with("res://") else "res://sounds/" + file
		if ResourceLoader.exists(path):
			player.stream = load(path)
			player.autoplay = true
		else:
			push_warning("%s: there is no sound at %s" % [node.name, path])
	_add(node, player, "Sound")


## Puts a model from the model folder at the node. It brings its own collision and lights.
func _use_own_model(node: Node3D, type: String) -> bool:
	for extension: String in [".tscn", ".glb"]:
		var path := MODEL_FOLDER + type + extension
		if not ResourceLoader.exists(path):
			continue
		var model: Node = load(path).instantiate(PackedScene.GEN_EDIT_STATE_INSTANCE)
		if node is MeshInstance3D:
			node.mesh = null
		for part in node.get_children():
			node.remove_child(part)
			part.free()
		_add(node, model, "Model")
		return true
	return false


## Nodes are only saved with the scene when the scene owns them.
func _add(parent: Node, child: Node, child_name: String) -> void:
	child.name = child_name
	parent.add_child(child)
	child.owner = _scene
