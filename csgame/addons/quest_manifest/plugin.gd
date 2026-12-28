@tool
extends EditorPlugin

## Meta Horizon OS launches an app in VR from its own intent category, which
## Godot's core OpenXR export does not add.
var export_plugin := QuestManifestExport.new()


func _enter_tree() -> void:
	add_export_plugin(export_plugin)


func _exit_tree() -> void:
	remove_export_plugin(export_plugin)


class QuestManifestExport extends EditorExportPlugin:
	func _get_name() -> String:
		return "QuestManifest"

	func _supports_platform(platform: EditorExportPlatform) -> bool:
		return platform is EditorExportPlatformAndroid

	func _quest() -> bool:
		if not get_export_preset().get_custom_features().split(",").has("quest"):
			return false
		# The OpenXR Vendors plugin (installed separately) writes the
		# same entries itself when its Meta export is on; adding them twice fails.
		var vendors := FileAccess.file_exists("res://addons/godotopenxrvendors/plugin.gdextension")
		return not (vendors and get_option("xr_features/enable_meta_plugin"))

	func _get_android_manifest_application_element_contents(_platform: EditorExportPlatform, _debug: bool) -> String:
		if not _quest():
			return ""
		return '<meta-data android:name="com.oculus.supportedDevices" android:value="quest2|questpro|quest3|quest3s" />\n'

	func _get_android_manifest_activity_element_contents(_platform: EditorExportPlatform, _debug: bool) -> String:
		if not _quest():
			return ""
		return """<intent-filter>
	<action android:name="android.intent.action.MAIN" />
	<category android:name="com.oculus.intent.category.VR" />
</intent-filter>
"""
