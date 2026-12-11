@discriminator('mode')
@export()
type JobTrigger = JobTriggerManual | JobTriggerSchedule

@export()
type JobTriggerManual = {
  mode: 'Manual'
}

@export()
type JobTriggerSchedule = {
  mode: 'Schedule'

  @description('Cron expression, evaluated in UTC by the platform, for example "0 2 * * *".')
  @minLength(9)
  cronExpression: string
}
