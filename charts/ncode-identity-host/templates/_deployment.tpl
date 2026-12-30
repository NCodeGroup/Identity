{{/*
The host's Deployment of one component: the serving pods ("server") or the pods that only drain the dispatch outbox
("worker"). Both run the same image, configuration and probes. Takes the root context as root and the component.
*/}}
{{- define "identity-host.deployment" -}}
{{- $worker := eq .component "worker" }}
{{- with .root }}
{{- include "identity-host.validate" . }}
{{- include "identity-host.backendTls.validate" . }}
{{- $shared := include "identity-host.coordinationShared" .Values.coordination }}
{{- $googleCloudCredentials := include "identity-host.kmsCredentials.googleCloudCredentialConfiguration" (include "identity-host.kmsCredentials.server" . | fromYaml) }}
{{- $mailCredentials := include "identity-host.kmsCredentials.mail" . | fromYaml }}
{{- /* The server's credentials and the mail's never both carry the AWS identity, so at most one renders the sidecar. */}}
{{- $awsSidecar := printf "%s%s" (include "identity-host.kmsCredentials.awsSidecar" (include "identity-host.kmsCredentials.server" . | fromYaml)) (include "identity-host.kmsCredentials.awsSidecar" $mailCredentials) | trim }}
{{- $backupAnnotations := include "identity-host.backupAnnotations" . | trim }}
{{- $probeHost := include "identity-host.probeHost" . }}
apiVersion: apps/v1
kind: Deployment
metadata:
  name: {{ if $worker }}{{ include "identity-host.workerFullname" . }}{{ else }}{{ include "identity-host.fullname" . }}{{ end }}
  labels:
    {{- if $worker }}
    {{- include "identity-host.workerLabels" . | nindent 4 }}
    {{- else }}
    {{- include "identity-host.labels" . | nindent 4 }}
    {{- end }}
spec:
  replicas: {{ if $worker }}{{ .Values.worker.replicaCount }}{{ else }}{{ .Values.replicaCount }}{{ end }}
  revisionHistoryLimit: 5
  strategy:
    {{- if $shared }}
    # A new replica is ready before an old one stops, so the release never drops below its replica count.
    type: RollingUpdate
    rollingUpdate:
      maxSurge: 1
      maxUnavailable: 0
    {{- else }}
    # On the in-process coordination provider each replica holds its coordination state in process, so two replicas
    # must never run at once, not even during an update. Recreate waits until the old pod has terminated; a rolling
    # update with maxSurge 0 starts the new pod as soon as the old one begins terminating, while it may still be serving.
    type: Recreate
    {{- end }}
  selector:
    matchLabels:
      {{- if $worker }}
      {{- include "identity-host.workerSelectorLabels" . | nindent 6 }}
      {{- else }}
      {{- include "identity-host.selectorLabels" . | nindent 6 }}
      {{- end }}
  template:
    metadata:
      labels:
        {{- if $worker }}
        {{- include "identity-host.workerLabels" . | nindent 8 }}
        {{- else }}
        {{- include "identity-host.labels" . | nindent 8 }}
        {{- end }}
        {{- with .Values.podLabels }}
        {{- toYaml . | nindent 8 }}
        {{- end }}
      {{- if or .Values.podAnnotations $googleCloudCredentials $backupAnnotations }}
      annotations:
        {{- with .Values.podAnnotations }}
        {{- toYaml . | nindent 8 }}
        {{- end }}
        {{- with $backupAnnotations }}
        {{- . | nindent 8 }}
        {{- end }}
        {{- if $googleCloudCredentials }}
        # A changed configuration restarts the pods, which read it only at start.
        checksum/google-cloud-credentials: {{ sha256sum $googleCloudCredentials | quote }}
        {{- end }}
      {{- end }}
    spec:
      serviceAccountName: {{ include "identity-host.serviceAccountName" . }}
      {{- include "identity-host.processNamespace" . | nindent 6 }}
      # The host never calls the Kubernetes API.
      automountServiceAccountToken: false
      {{- with include "identity-host.imagePullSecrets" . }}
      {{- . | trim | nindent 6 }}
      {{- end }}
      {{- with .Values.priorityClassName }}
      priorityClassName: {{ . }}
      {{- end }}
      terminationGracePeriodSeconds: {{ .Values.terminationGracePeriodSeconds }}
      # The restricted Pod Security Standard: the image's non-root 'app' user, whose group can read the mounted keys.
      securityContext:
        {{- include "identity-host.podSecurityContext" . | nindent 8 }}
      {{- if .Values.topologySpread.enabled }}
      topologySpreadConstraints:
        - maxSkew: {{ .Values.topologySpread.maxSkew }}
          topologyKey: {{ .Values.topologySpread.topologyKey }}
          whenUnsatisfiable: {{ .Values.topologySpread.whenUnsatisfiable }}
          labelSelector:
            matchLabels:
              {{- if $worker }}
              {{- include "identity-host.workerSelectorLabels" . | nindent 14 }}
              {{- else }}
              {{- include "identity-host.selectorLabels" . | nindent 14 }}
              {{- end }}
      {{- end }}
      {{- with $awsSidecar }}
      initContainers:
        {{- . | nindent 8 }}
      {{- end }}
      containers:
        - name: host
          image: {{ include "identity-host.image" . | quote }}
          imagePullPolicy: {{ .Values.image.pullPolicy }}
          securityContext:
            {{- include "identity-host.containerSecurityContext" . | nindent 12 }}
          ports:
            - name: https
              containerPort: 8443
              protocol: TCP
          env:
            {{- include "identity-host.hostEnv" . | trim | nindent 12 }}
            {{- with include "identity-host.mailEnv" . }}
            {{- . | trim | nindent 12 }}
            {{- end }}
            {{- with include "identity-host.kmsCredentials.awsEnv" $mailCredentials }}
            {{- . | trim | nindent 12 }}
            {{- end }}
            {{- include "identity-host.backendTls.env" . | nindent 12 }}
            {{- if or $worker .Values.worker.enabled }}
            {{- /* The worker deployment drains the dispatch outbox and the serving pods leave it to the worker (ADR-1558). */}}
            - name: Dispatch__Drain__Enabled
              value: {{ $worker | quote }}
            {{- end }}
            {{- if and (not $worker) .Values.setup.token.existingSecret }}
            - name: Setup__Token
              valueFrom:
                secretKeyRef:
                  name: {{ .Values.setup.token.existingSecret }}
                  key: {{ .Values.setup.token.key | quote }}
            {{- end }}
            {{- if and (not $worker) .Values.managementConsole.enabled }}
            - name: Setup__Wizard__ManagementConsole__BaseUrl
              value: {{ printf "https://%s" .Values.managementConsole.host | quote }}
            - name: Setup__Wizard__ManagementConsole__ClientId
              value: {{ .Values.setup.managementConsole.clientId | quote }}
            {{- end }}
          {{- with .Values.extraEnvFrom }}
          envFrom:
            {{- toYaml . | nindent 12 }}
          {{- end }}
          # The kubelet sends the pod's IP as the Host header, which AllowedHosts rejects, so each probe names an allowed
          # host.
          startupProbe:
            httpGet:
              path: /health/live
              port: https
              scheme: HTTPS
              httpHeaders:
                - name: Host
                  value: {{ $probeHost | quote }}
            periodSeconds: {{ .Values.probes.startup.periodSeconds }}
            timeoutSeconds: {{ .Values.probes.startup.timeoutSeconds }}
            failureThreshold: {{ .Values.probes.startup.failureThreshold }}
          livenessProbe:
            httpGet:
              path: /health/live
              port: https
              scheme: HTTPS
              httpHeaders:
                - name: Host
                  value: {{ $probeHost | quote }}
            periodSeconds: {{ .Values.probes.liveness.periodSeconds }}
            timeoutSeconds: {{ .Values.probes.liveness.timeoutSeconds }}
            failureThreshold: {{ .Values.probes.liveness.failureThreshold }}
          readinessProbe:
            httpGet:
              path: /health/ready
              port: https
              scheme: HTTPS
              httpHeaders:
                - name: Host
                  value: {{ $probeHost | quote }}
            periodSeconds: {{ .Values.probes.readiness.periodSeconds }}
            timeoutSeconds: {{ .Values.probes.readiness.timeoutSeconds }}
            failureThreshold: {{ .Values.probes.readiness.failureThreshold }}
          lifecycle:
            # The image has no shell, so the drain uses the kubelet's sleep action rather than 'sleep' in the container.
            preStop:
              sleep:
                seconds: {{ .Values.preStopSleepSeconds }}
          {{- /* Only the Deployment's pods use a tenant's key, so only they request the key ring's device; the Jobs need none. */}}
          {{- with include "identity-host.containerResources" (dict "resources" (ternary (default .Values.resources .Values.worker.resources) .Values.resources $worker) "deviceResources" .Values.secretProtection.remoteKeyProviders.keyRing.deviceResources) }}
          {{- . | trim | nindent 10 }}
          {{- end }}
          volumeMounts:
            {{- include "identity-host.hostVolumeMounts" . | trim | nindent 12 }}
            {{- with include "identity-host.kmsCredentials.volumeMounts" $mailCredentials }}
            {{- . | trim | nindent 12 }}
            {{- end }}
            - name: backend-tls
              mountPath: /etc/ncode-identity/tls
              readOnly: true
      volumes:
        {{- include "identity-host.hostVolumes" . | trim | nindent 8 }}
        {{- with include "identity-host.kmsCredentials.volumes" $mailCredentials }}
        {{- . | trim | nindent 8 }}
        {{- end }}
        - name: backend-tls
          secret:
            secretName: {{ include "identity-host.backendTls.secretName" . }}
            defaultMode: 0440
      {{- $scheduling := . }}
      {{- if $worker }}
      {{- $scheduling = dict "Values" (dict "nodeSelector" (default .Values.nodeSelector .Values.worker.nodeSelector) "affinity" (default .Values.affinity .Values.worker.affinity) "tolerations" (default .Values.tolerations .Values.worker.tolerations)) }}
      {{- end }}
      {{- with include "identity-host.scheduling" $scheduling }}
      {{- . | trim | nindent 6 }}
      {{- end }}
{{- end }}
{{- end }}
