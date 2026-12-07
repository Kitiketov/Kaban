{{- define "kaban.labels" -}}
app.kubernetes.io/part-of: kaban
app.kubernetes.io/instance: {{ .Release.Name }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
helm.sh/chart: {{ .Chart.Name }}-{{ .Chart.Version }}
{{- end -}}

{{- define "kaban.componentSelectorLabels" -}}
app.kubernetes.io/name: {{ .name }}
app.kubernetes.io/instance: {{ .root.Release.Name }}
{{- end -}}

{{- define "kaban.componentLabels" -}}
app.kubernetes.io/name: {{ .name }}
{{ include "kaban.labels" .root }}
app.kubernetes.io/version: {{ .root.Values.image.tag | quote }}
{{- end -}}

{{- define "kaban.image" -}}
{{ required "image.registry is required" .root.Values.image.registry }}/{{ .name }}:{{ required "image.tag is required" .root.Values.image.tag }}
{{- end -}}

{{- define "kaban.dotnetEnv" -}}
- name: ASPNETCORE_ENVIRONMENT
  value: {{ .root.Values.aspnetcoreEnvironment | quote }}
- name: ASPNETCORE_URLS
  value: {{ printf "http://0.0.0.0:%v" .port | quote }}
- name: HOME
  value: /tmp
- name: DOTNET_EnableDiagnostics
  value: "0"
{{- end -}}

{{- define "kaban.rabbitmqEnv" -}}
- name: RabbitMq__Host
  value: rabbitmq
- name: RabbitMq__Username
  value: {{ .Values.rabbitmq.user | quote }}
- name: RabbitMq__Password
  valueFrom:
    secretKeyRef:
      name: {{ printf "%s-secrets" .Release.Name }}
      key: rabbitmq-password
{{- end -}}

{{- define "kaban.otelEnv" -}}
- name: OTEL_SERVICE_NAME
  value: {{ printf "kaban-%s" .name | quote }}
- name: OTEL_RESOURCE_ATTRIBUTES
  value: {{ printf "deployment.environment.name=%s" (.root.Values.aspnetcoreEnvironment | lower) | quote }}
{{- if .root.Values.otel.endpoint }}
- name: OTEL_EXPORTER_OTLP_ENDPOINT
  value: {{ .root.Values.otel.endpoint | quote }}
- name: OTEL_EXPORTER_OTLP_PROTOCOL
  value: {{ .root.Values.otel.protocol | quote }}
{{- end }}
{{- end -}}
