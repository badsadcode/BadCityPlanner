extends Node3D
## Drive around in the exported world. Everything here is a stand-in: keep what is useful, throw away the rest.

const WORLD := "res://world.glb"
const HELP := "WASD or arrows drive   Space handbrake   R back to the start   N day or night"
const KEYS := {
	"forward": [KEY_W, KEY_UP], "back": [KEY_S, KEY_DOWN], "left": [KEY_A, KEY_LEFT], "right": [KEY_D, KEY_RIGHT],
	"handbrake": [KEY_SPACE], "reset": [KEY_R], "night": [KEY_N],
}

var car: Car
var _start := Transform3D(Basis.IDENTITY, Vector3(0, 2, 0))
var _camera := Camera3D.new()
var _sun := DirectionalLight3D.new()
var _environment := Environment.new()
var _label := Label.new()
var _is_night := false


func _ready() -> void:
	for action: String in KEYS:
		InputMap.add_action(action)
		for key: Key in KEYS[action]:
			var event := InputEventKey.new()
			event.physical_keycode = key
			InputMap.action_add_event(action, event)
	_add_sky()
	_label.position = Vector2(24, 20)
	_label.add_theme_font_size_override("font_size", 20)
	_label.add_theme_constant_override("outline_size", 6)
	_label.add_theme_color_override("font_outline_color", Color.BLACK)
	add_child(_label)
	add_child(_camera)
	_camera.far = 4000

	if not ResourceLoader.exists(WORLD):
		_label.text = "There is no world yet.\nExport one from Bad City Planner as world.glb into this project's folder, and start again."
		return
	add_child((load(WORLD) as PackedScene).instantiate())
	_start = _find_start()
	car = Car.new()
	add_child(car)
	_set_night(false)
	_reset()


## A spawn point called "Start", or else the first one. Rotation 0 looks north.
func _find_start() -> Transform3D:
	var spawns := get_tree().get_nodes_in_group("marker.spawn")
	if spawns.is_empty():
		return _start
	var best: Node3D = spawns[0]
	for spawn: Node3D in spawns:
		if spawn.get_meta("extras")["name"] == "Start":
			best = spawn
	return best.global_transform.orthonormalized().translated(Vector3.UP)


func _reset() -> void:
	# Godot's vehicles drive towards +Z, everything else looks towards -Z.
	car.global_transform = _start.rotated_local(Vector3.UP, PI)
	car.linear_velocity = Vector3.ZERO
	car.angular_velocity = Vector3.ZERO
	car.reset_physics_interpolation()
	_camera.global_position = _camera_goal()


func _physics_process(delta: float) -> void:
	if car == null:
		return
	# Off the bridge and into the sea.
	if Input.is_action_just_pressed("reset") or car.global_position.y < -15:
		_reset()
	if Input.is_action_just_pressed("night"):
		_set_night(not _is_night)
	_camera.global_position = _camera.global_position.lerp(_camera_goal(), 1 - exp(-6 * delta))
	_camera.look_at(car.global_position + Vector3.UP * 1.2)
	_label.text = "%d km/h\n%s" % [car.linear_velocity.length() * 3.6, HELP]


## Behind the car, but in front of whatever is in between.
func _camera_goal() -> Vector3:
	var ahead := car.global_basis.z.slide(Vector3.UP).normalized()
	var from := car.global_position + Vector3.UP * 1.5
	var goal := car.global_position - ahead * 7.5 + Vector3.UP * 3
	var query := PhysicsRayQueryParameters3D.create(from, goal)
	query.exclude = [car.get_rid()]
	var hit := get_world_3d().direct_space_state.intersect_ray(query)
	return goal if hit.is_empty() else from.lerp(hit["position"], 0.9)


func _add_sky() -> void:
	var sky := Sky.new()
	sky.sky_material = ProceduralSkyMaterial.new()
	_environment.background_mode = Environment.BG_SKY
	_environment.sky = sky
	# The bright sky alone would wash out the pastel colours.
	_environment.ambient_light_source = Environment.AMBIENT_SOURCE_COLOR
	_environment.tonemap_mode = Environment.TONE_MAPPER_LINEAR
	# Otherwise the sea mirrors the pale horizon and turns white.
	_environment.reflected_light_source = Environment.REFLECTION_SOURCE_DISABLED
	_environment.fog_enabled = true
	_environment.fog_density = 0.0006
	var holder := WorldEnvironment.new()
	holder.environment = _environment
	add_child(holder)
	_sun.rotation_degrees = Vector3(-42, 50, 0)
	_sun.shadow_enabled = true
	_sun.directional_shadow_max_distance = 300
	add_child(_sun)


func _set_night(on: bool) -> void:
	_is_night = on
	_sun.light_energy = 0.08 if on else 0.95
	_sun.light_color = Color("8fa8ff") if on else Color("fff0dc")
	var sky: ProceduralSkyMaterial = _environment.sky.sky_material
	sky.sky_top_color = Color("0a0d24") if on else Color("5c73c7")
	sky.sky_horizon_color = Color("2b2145") if on else Color("f2c4ba")
	sky.ground_horizon_color = sky.sky_horizon_color
	sky.ground_bottom_color = sky.sky_top_color
	_environment.fog_light_color = sky.sky_horizon_color
	_environment.ambient_light_color = Color("5a5f9c") if on else Color("b9bde0")
	_environment.ambient_light_energy = 0.45 if on else 0.55
	for lamp: Light3D in get_tree().get_nodes_in_group("streetlights"):
		lamp.visible = on
	car.set_headlights(on)


## A box on wheels.
class Car extends VehicleBody3D:
	const POWER := 5200.0
	const TOP_SPEED := 45.0
	const PAINT := Color("ff5c9a")

	var _headlights: Array[SpotLight3D] = []

	func _init() -> void:
		mass = 1200
		center_of_mass_mode = RigidBody3D.CENTER_OF_MASS_MODE_CUSTOM
		center_of_mass = Vector3(0, 0.25, 0)
		_add_box(Vector3(1.8, 0.55, 4.2), Vector3(0, 0.6, 0), PAINT)
		_add_box(Vector3(1.5, 0.5, 2.0), Vector3(0, 1.1, -0.2), Color("2a2438"))
		var hull := CollisionShape3D.new()
		var shape := BoxShape3D.new()
		shape.size = Vector3(1.8, 0.8, 4.2)
		hull.shape = shape
		hull.position.y = 0.8
		add_child(hull)
		for side: float in [-1, 1]:
			for end: float in [-1, 1]:
				_add_wheel(Vector3(side * 0.85, 0.5, end * 1.35), end > 0)
			var lamp := SpotLight3D.new()
			lamp.position = Vector3(side * 0.6, 0.7, 2.15)
			lamp.rotation_degrees = Vector3(-6, 180, 0)
			lamp.spot_range = 45
			lamp.spot_angle = 28
			lamp.light_energy = 12
			add_child(lamp)
			_headlights.append(lamp)

	func set_headlights(on: bool) -> void:
		for lamp in _headlights:
			lamp.visible = on

	func _physics_process(delta: float) -> void:
		var speed := linear_velocity.dot(global_basis.z)
		var pedal := Input.get_axis("back", "forward")
		# The other pedal brakes first.
		var is_braking := pedal * speed < -1
		var limit := TOP_SPEED if pedal > 0 else TOP_SPEED / 4
		engine_force = 0.0 if is_braking or absf(speed) > limit else pedal * POWER
		brake = 60.0 if is_braking or Input.is_action_pressed("handbrake") else (0.0 if pedal != 0 else 4.0)
		# The faster, the less the wheels turn.
		var turn := 0.6 / (1 + absf(speed) * 0.09)
		steering = move_toward(steering, Input.get_axis("right", "left") * turn, delta * 1.8)

	func _add_box(size: Vector3, at: Vector3, color: Color) -> void:
		var mesh := BoxMesh.new()
		mesh.size = size
		_add_mesh(self, mesh, color).position = at

	func _add_wheel(at: Vector3, is_front: bool) -> void:
		var wheel := VehicleWheel3D.new()
		wheel.position = at
		wheel.use_as_steering = is_front
		wheel.use_as_traction = not is_front
		wheel.wheel_radius = 0.35
		wheel.wheel_rest_length = 0.15
		wheel.suspension_travel = 0.25
		wheel.suspension_stiffness = 50
		wheel.damping_compression = 3.5
		wheel.damping_relaxation = 5
		wheel.suspension_max_force = 20000
		wheel.wheel_friction_slip = 3
		wheel.wheel_roll_influence = 0.05
		var mesh := CylinderMesh.new()
		mesh.top_radius = 0.35
		mesh.bottom_radius = 0.35
		mesh.height = 0.25
		_add_mesh(wheel, mesh, Color("17151d")).rotation_degrees.z = 90
		add_child(wheel)

	static func _add_mesh(parent: Node, mesh: PrimitiveMesh, color: Color) -> MeshInstance3D:
		var material := StandardMaterial3D.new()
		material.albedo_color = color
		material.roughness = 0.4
		mesh.material = material
		var instance := MeshInstance3D.new()
		instance.mesh = mesh
		parent.add_child(instance)
		return instance
