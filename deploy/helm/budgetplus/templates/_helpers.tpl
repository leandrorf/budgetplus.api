{{/* Rótulos comuns de uma peça. */}}
{{- define "budgetplus.labels" -}}
app.kubernetes.io/name: {{ . }}
app.kubernetes.io/part-of: budgetplus
{{- end }}

{{/* Connection string do banco de um serviço, pela chave em .Values.databases. */}}
{{- define "budgetplus.connectionString" -}}
{{- $db := index .root.Values.databases .key -}}
server={{ $db.host }};port=3306;database={{ $db.name }};user={{ $db.user }};password={{ $db.password }};
{{- end }}

{{/* Origens aceitas no CORS das APIs: o app e as extras. */}}
{{- define "budgetplus.corsEnv" -}}
- name: Cors__AllowedOrigins__0
  value: {{ .Values.public.appUrl | quote }}
{{- range $i, $origin := .Values.public.extraCorsOrigins }}
- name: Cors__AllowedOrigins__{{ add1 $i }}
  value: {{ $origin | quote }}
{{- end }}
{{- end }}

{{/*
Variáveis comuns às APIs .NET: ambiente, telemetria e validação do token do usuário. As chaves vêm do endereço interno
do provedor; o emissor validado é o público, com barra final (ADR-0036, decisão 3).
*/}}
{{- define "budgetplus.apiEnv" -}}
- name: ASPNETCORE_ENVIRONMENT
  value: Production
- name: OTEL_EXPORTER_OTLP_ENDPOINT
  value: http://otel-collector:4317
- name: OTEL_METRIC_EXPORT_INTERVAL
  value: "15000"
- name: Jwt__Authority
  value: {{ printf "%s/" (trimSuffix "/" .Values.public.identityUrl) | quote }}
- name: Jwt__MetadataAddress
  value: http://identity:8080/.well-known/openid-configuration
- name: Jwt__Audience
  value: expense-tracking-api
{{ include "budgetplus.corsEnv" . }}
{{- end }}

{{/* Token de serviço (client credentials) no provedor, pelo endereço interno. */}}
{{- define "budgetplus.serviceAuthEnv" -}}
- name: ServiceAuth__TokenEndpoint
  value: http://identity:8080/oauth/token
- name: ServiceAuth__ClientId
  value: expense-tracking-service
- name: ServiceAuth__ClientSecret
  valueFrom:
    secretKeyRef: { name: budgetplus-secrets, key: service-client-secret }
{{- end }}

{{/*
Deployment e Service de uma API .NET (porta 8080). Parâmetros: root, name, image, db (chave em .Values.databases ou
vazio), nodePort (vazio: só ClusterIP) e env (YAML já indentado com as variáveis próprias da API).
As probes usam os /health/live e /health/ready que todas as APIs têm. O init container espera a porta do banco: a API
aplica as migrations ao subir (uma réplica; o modo "só migrar" da decisão 6 vem depois).
*/}}
{{- define "budgetplus.api" -}}
{{- $root := .root -}}
apiVersion: apps/v1
kind: Deployment
metadata:
  name: {{ .name }}
  labels: {{- include "budgetplus.labels" .name | nindent 4 }}
spec:
  replicas: 1
  selector:
    matchLabels: {{- include "budgetplus.labels" .name | nindent 6 }}
  template:
    metadata:
      labels: {{- include "budgetplus.labels" .name | nindent 8 }}
    spec:
      {{- if .db }}
      {{- $db := index $root.Values.databases .db }}
      initContainers:
        - name: wait-db
          image: {{ $root.Values.images.wait }}
          imagePullPolicy: {{ $root.Values.imagePullPolicy }}
          command: ["sh", "-c", "until nc -z {{ $db.host }} 3306; do echo esperando {{ $db.host }}; sleep 2; done"]
      {{- end }}
      containers:
        - name: {{ .name }}
          image: {{ .image }}
          imagePullPolicy: {{ $root.Values.imagePullPolicy }}
          ports:
            - { name: http, containerPort: 8080 }
          env:
            {{- include "budgetplus.apiEnv" $root | nindent 12 }}
            {{- .env | nindent 12 }}
          readinessProbe:
            httpGet: { path: /health/ready, port: http }
            periodSeconds: 10
            timeoutSeconds: 5
            failureThreshold: 3
          livenessProbe:
            httpGet: { path: /health/live, port: http }
            initialDelaySeconds: 30
            periodSeconds: 20
            timeoutSeconds: 5
            failureThreshold: 6
          resources: {{- toYaml $root.Values.apiResources | nindent 12 }}
---
apiVersion: v1
kind: Service
metadata:
  name: {{ .name }}
  labels: {{- include "budgetplus.labels" .name | nindent 4 }}
spec:
  type: {{ if .nodePort }}NodePort{{ else }}ClusterIP{{ end }}
  selector: {{- include "budgetplus.labels" .name | nindent 4 }}
  ports:
    - name: http
      port: 8080
      targetPort: http
      {{- if .nodePort }}
      nodePort: {{ .nodePort }}
      {{- end }}
{{- end }}
